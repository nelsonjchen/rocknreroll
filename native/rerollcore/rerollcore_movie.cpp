// Film playback for the C# port's movie backend (Host/NativeMovieBackend.cs):
// streams the MPEG-1 video out of REROLL's CRI USM films and decodes it with
// pl_mpeg (third_party/pl_mpeg.h, MIT). The ADX audio is decoded by the C#
// side (Import/UsmFilm.cs). No conversion step: the player's own .usm files
// play as they are.
//
// USM: a sequence of chunks, each a fourcc and a big-endian size, then a
// header whose byte 1 is the payload offset, bytes 2-3 the trailing padding
// and byte 7's low bits the kind (0 = stream data). "@SFV" chunks carry the
// video elementary stream.
#ifdef _WIN32
#define _CRT_SECURE_NO_WARNINGS // _wfopen and pl_mpeg's fopen under /WX
#endif
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#define RC_EXPORT extern "C" __declspec(dllexport)
#else
#define RC_EXPORT extern "C" __attribute__((visibility("default")))
#endif

#if defined(__clang__)
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Weverything"
#elif defined(__GNUC__)
#pragma GCC diagnostic push
#pragma GCC diagnostic ignored "-Wall"
#elif defined(_MSC_VER)
#pragma warning(push, 0)
#endif
#define PL_MPEG_IMPLEMENTATION
#include "third_party/pl_mpeg.h"
#if defined(__clang__)
#pragma clang diagnostic pop
#elif defined(__GNUC__)
#pragma GCC diagnostic pop
#elif defined(_MSC_VER)
#pragma warning(pop)
#endif

namespace {

constexpr uint32_t FourccVideo = 0x56465340; // "@SFV" read little-endian
constexpr size_t LoadChunkBytes = 256 * 1024;

struct Movie
{
    FILE* file = nullptr;
    plm_buffer_t* buffer = nullptr;
    plm_video_t* video = nullptr;
    uint8_t* chunk = nullptr;
    size_t chunkCapacity = 0;
    bool ended = false;
    bool failed = false;
    bool tmpgexs = false;
};

// TMPGEnc's user-data marker for 11-bit intra DC precision. REROLL's films
// carry it in every GOP header.
bool HasTmpgexs(const uint8_t* data, size_t size)
{
    static const uint8_t marker[] = {0, 'T', 'M', 'P', 'G', 'E', 'X', 'S', 0};
    for (size_t i = 0; i + sizeof(marker) <= size; i++)
        if (data[i] == 0 && data[i + 1] == 'T' && memcmp(data + i, marker, sizeof(marker)) == 0) return true;
    return false;
}

FILE* OpenUtf8(const char* path)
{
#ifdef _WIN32
    int count = MultiByteToWideChar(CP_UTF8, 0, path, -1, nullptr, 0);
    if (count <= 0) return nullptr;
    wchar_t* wide = static_cast<wchar_t*>(malloc(sizeof(wchar_t) * count));
    MultiByteToWideChar(CP_UTF8, 0, path, -1, wide, count);
    FILE* f = _wfopen(wide, L"rb");
    free(wide);
    return f;
#else
    return fopen(path, "rb");
#endif
}

bool Skip(FILE* f, long count) { return count == 0 || fseek(f, count, SEEK_CUR) == 0; }

// Appends USM video payloads to the decoder's buffer until about
// LoadChunkBytes were added or the file ends.
void Load(plm_buffer_t* buffer, void* user)
{
    auto* m = static_cast<Movie*>(user);
    // Like pl_mpeg's file loader: a load that adds nothing marks the end.
    // (signal_end alone is undone once read bytes are discarded.)
    if (m->ended) { buffer->has_ended = 1; return; }
    size_t added = 0;
    while (added < LoadChunkBytes)
    {
        uint8_t head[16];
        if (fread(head, 1, 8, m->file) != 8) { m->ended = true; break; }
        uint32_t fourcc = head[0] | (head[1] << 8) | (head[2] << 16) | (uint32_t(head[3]) << 24);
        uint32_t size = (uint32_t(head[4]) << 24) | (head[5] << 16) | (head[6] << 8) | head[7];
        if (size < 8) { m->ended = true; m->failed = size != 0; break; }
        if (fourcc != FourccVideo)
        {
            if (!Skip(m->file, size)) { m->ended = true; break; }
            continue;
        }
        if (fread(head + 8, 1, 8, m->file) != 8) { m->ended = true; break; }
        uint32_t payloadOffset = head[9];
        uint32_t padding = (head[10] << 8) | head[11];
        int kind = head[15] & 3;
        if (payloadOffset < 8 || payloadOffset + padding > size)
        {
            m->ended = true;
            m->failed = true;
            break;
        }
        uint32_t payload = size - payloadOffset - padding;
        if (!Skip(m->file, payloadOffset - 8)) { m->ended = true; break; }
        if (kind != 0 || payload == 0)
        {
            if (!Skip(m->file, payload + padding)) { m->ended = true; break; }
            continue;
        }
        if (payload > m->chunkCapacity)
        {
            free(m->chunk);
            m->chunkCapacity = payload;
            m->chunk = static_cast<uint8_t*>(malloc(payload));
        }
        if (fread(m->chunk, 1, payload, m->file) != payload) { m->ended = true; break; }
        if (!m->tmpgexs && HasTmpgexs(m->chunk, payload))
        {
            m->tmpgexs = true;
            if (m->video) plm_video_set_intra_dc_precision(m->video, 3);
        }
        plm_buffer_write(buffer, m->chunk, payload);
        added += payload;
        if (!Skip(m->file, padding)) { m->ended = true; break; }
    }
    if (m->ended) plm_buffer_signal_end(buffer);
}

bool Start(Movie* m)
{
    m->ended = false;
    m->buffer = plm_buffer_create_with_capacity(4 * 1024 * 1024);
    plm_buffer_set_load_callback(m->buffer, Load, m);
    m->video = nullptr;
    m->tmpgexs = false;
    // Load the first chunks before the decoder looks for its sequence
    // header, so the marker is known before the first picture.
    Load(m->buffer, m);
    m->video = plm_video_create_with_buffer(m->buffer, 1);
    if (m->tmpgexs) plm_video_set_intra_dc_precision(m->video, 3);
    return plm_video_has_header(m->video) && plm_video_get_width(m->video) > 0;
}

void Stop(Movie* m)
{
    if (m->video) plm_video_destroy(m->video);
    m->video = nullptr;
    m->buffer = nullptr;
}

} // namespace

RC_EXPORT int rc_movie_abi_version() { return 1; }

/// Opens a .usm film; null when the file is missing or has no MPEG-1 video.
RC_EXPORT void* rc_movie_open(const char* pathUtf8)
{
    auto* m = new Movie();
    m->file = OpenUtf8(pathUtf8);
    if (!m->file || !Start(m))
    {
        if (m->file) fclose(m->file);
        Stop(m);
        delete m;
        return nullptr;
    }
    return m;
}

RC_EXPORT void rc_movie_info(void* handle, int32_t* width, int32_t* height, double* framerate)
{
    auto* m = static_cast<Movie*>(handle);
    *width = plm_video_get_width(m->video);
    *height = plm_video_get_height(m->video);
    *framerate = plm_video_get_framerate(m->video);
}

/// Decodes the next frame in presentation order into RGBA rows (top row
/// first; alpha is left as the caller set it). Returns 1 with the frame's
/// time in seconds, 0 at the end, -1 if the file is damaged.
RC_EXPORT int32_t rc_movie_decode(void* handle, uint8_t* rgba, int32_t stride, double* time)
{
    auto* m = static_cast<Movie*>(handle);
    plm_frame_t* frame = plm_video_decode(m->video);
    if (!frame) return m->failed ? -1 : 0;
    if (rgba) plm_frame_to_rgba(frame, rgba, stride);
    *time = frame->time;
    return 1;
}

/// Back to the first frame (looping films).
RC_EXPORT void rc_movie_rewind(void* handle)
{
    auto* m = static_cast<Movie*>(handle);
    Stop(m);
    fseek(m->file, 0, SEEK_SET);
    m->failed = false;
    Start(m);
}

RC_EXPORT void rc_movie_close(void* handle)
{
    auto* m = static_cast<Movie*>(handle);
    if (!m) return;
    Stop(m);
    if (m->file) fclose(m->file);
    free(m->chunk);
    delete m;
}
