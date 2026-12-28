// Native gameplay-core kernels for the C# port (csgame), called through
// P/Invoke (Host/NativeCore.cs). A plain C ABI library, not a GDExtension:
// the C# port's per-frame code is managed, and a C ABI is the direct way for
// it to call native code (the same pattern as the simulation library).
//
// Kernel 1: the ray query's candidate scan (HostPhysics.QueryWorld). Per
// ray, the slab test over every candidate's cached world bounds, then the
// mesh BVH and triangle tests for mesh colliders. The C# side owns the
// typed rows (unmanaged memory it writes when a candidate changes), checks
// eligibility, builds the hit and sorts. Arithmetic mirrors the C# code
// operation for operation; build without FP contraction or fast-math so
// results stay bit-identical (`--verify-native-gm` checks every ray).
#include <cmath>
#include <cstdint>

#ifdef _WIN32
#define RC_EXPORT extern "C" __declspec(dllexport)
#else
#define RC_EXPORT extern "C" __attribute__((visibility("default")))
#endif

namespace {

struct V3 { float x, y, z; };

struct RcNode { V3 min, max; int32_t firstChild, next, start, count; };
struct RcTri { V3 v0, e1, e2, normal; };
struct RcMesh { int32_t triCount, nodeCount; const RcNode* nodes; const int32_t* order; const RcTri* tris; };

// Row kinds, written by QueryWorld.CandidateBuffer.WriteRow.
enum : int32_t { KindManagedAlways = 0, KindManagedAfterSlab = 1, KindMesh = 2, KindNever = 3 };

struct RcRow
{
    V3 min, max;
    float m[12]; // world-to-local, row-major 3x4 (m00 m01 m02 m03 m10 ... m23)
    int32_t kind, pad;
    const RcMesh* mesh;
};

// Event kinds returned to C#, in candidate order.
enum : int32_t { EventManaged = 0, EventMeshHit = 1 };
struct RcEvent { int32_t index, kind; float u; int32_t triangle; };

static_assert(sizeof(RcNode) == 40, "RcNode layout");
static_assert(sizeof(RcTri) == 48, "RcTri layout");
static_assert(sizeof(RcRow) == 88, "RcRow layout");
static_assert(sizeof(RcEvent) == 16, "RcEvent layout");

inline V3 sub(V3 a, V3 b) { return {a.x - b.x, a.y - b.y, a.z - b.z}; }
inline float dot(V3 a, V3 b) { return a.x * b.x + a.y * b.y + a.z * b.z; }
inline V3 cross(V3 a, V3 b) { return {a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x}; }
inline V3 point3x4(const float* m, V3 p)
{
    return {m[0] * p.x + m[1] * p.y + m[2] * p.z + m[3],
            m[4] * p.x + m[5] * p.y + m[6] * p.z + m[7],
            m[8] * p.x + m[9] * p.y + m[10] * p.z + m[11]};
}

// QueryWorld.Slab.
inline bool slab(float o, float d, bool parallel, float inv, float lo, float hi, float& t0, float& t1)
{
    if (parallel) return !(o < lo || o > hi);
    float a = (lo - o) * inv, b = (hi - o) * inv;
    if (a > b) { float s = a; a = b; b = s; }
    if (a > t0) t0 = a;
    if (b < t1) t1 = b;
    return t0 <= t1;
}

// MeshBvh.SlabAxis.
inline bool slabAxis(float min, float max, float origin, float inverseDirection, float& t0, float& t1)
{
    float ta = (min - origin) * inverseDirection;
    float tb = (max - origin) * inverseDirection;
    if (ta > tb) { float s = ta; ta = tb; tb = s; }
    if (std::isnan(ta)) ta = -INFINITY;
    if (std::isnan(tb)) tb = INFINITY;
    if (ta > t0) t0 = ta;
    if (tb < t1) t1 = tb;
    return !(t0 > t1);
}

inline bool slabHit(const RcNode& n, V3 o, V3 invD, float tMax)
{
    float t0 = 0.0f, t1 = tMax;
    return slabAxis(n.min.x, n.max.x, o.x, invD.x, t0, t1)
        && slabAxis(n.min.y, n.max.y, o.y, invD.y, t0, t1)
        && slabAxis(n.min.z, n.max.z, o.z, invD.z, t0, t1);
}

// MeshBvh.Triangle (Möller–Trumbore, two-sided arithmetic).
inline bool triangle(const RcTri& tri, V3 o, V3 d, float& u)
{
    u = 0.0f;
    V3 p = cross(d, tri.e2);
    float det = dot(tri.e1, p);
    if (std::fabs(det) < 1E-12f) return false;
    float inv = 1.0f / det;
    V3 s = sub(o, tri.v0);
    float bu = dot(s, p) * inv;
    if (bu < 0.0f || bu > 1.0f) return false;
    V3 q = cross(s, tri.e1);
    float bv = dot(d, q) * inv;
    if (bv < 0.0f || bu + bv > 1.0f) return false;
    u = dot(tri.e2, q) * inv;
    return u >= 0.0f && u <= 1.0f;
}

// MeshBvh.Raycast: nearest hit along origin + u * segment, u in [0, 1].
bool bvhRaycast(const RcMesh& mesh, V3 origin, V3 segment, bool backfaces, float& u, int32_t& hitTriangle)
{
    u = 1.0f;
    hitTriangle = -1;
    if (mesh.triCount == 0) return false;
    V3 invD = {1.0f / segment.x, 1.0f / segment.y, 1.0f / segment.z};
    int32_t next = 0;
    float best = 1.0f;
    bool found = false;
    while (next >= 0)
    {
        const RcNode& n = mesh.nodes[next];
        next = n.next;
        if (!slabHit(n, origin, invD, best)) continue;
        if (n.firstChild < 0)
        {
            for (int32_t i = n.start; i < n.start + n.count; i++)
            {
                int32_t t = mesh.order[i];
                const RcTri& tri = mesh.tris[t];
                float facing = dot(segment, tri.normal);
                if (!backfaces && facing >= 0.0f) continue;
                float hitU;
                if (!triangle(tri, origin, segment, hitU) || (found ? hitU >= best : hitU > best)) continue;
                best = hitU;
                found = true;
                hitTriangle = t;
            }
        }
        else next = n.firstChild;
    }
    u = best;
    return found;
}

} // namespace

RC_EXPORT int32_t rc_abi_version() { return 1; }

/// One ray against `count` candidate rows. Writes at most one event per row,
/// in row order: rows whose exact test stays managed, and mesh rows the ray
/// hits (with the BVH's u and triangle). Returns the number of events.
RC_EXPORT int32_t rc_raycast(const RcRow* rows, int32_t count, const float* origin3, const float* dir3,
                             float length, int32_t backfaces, RcEvent* events)
{
    const V3 origin = {origin3[0], origin3[1], origin3[2]};
    const V3 dir = {dir3[0], dir3[1], dir3[2]};
    const float ox = origin.x, oy = origin.y, oz = origin.z, dx = dir.x, dy = dir.y, dz = dir.z;
    const bool px = std::fabs(dx) < 1e-12f, py = std::fabs(dy) < 1e-12f, pz = std::fabs(dz) < 1e-12f;
    const float ix = 1.0f / dx, iy = 1.0f / dy, iz = 1.0f / dz;
    // QueryWorld.RayMesh's segment end: origin + dir * length.
    const V3 end = {ox + dx * length, oy + dy * length, oz + dz * length};
    int32_t written = 0;
    for (int32_t i = 0; i < count; i++)
    {
        const RcRow& row = rows[i];
        const int32_t kind = row.kind;
        if (kind == KindNever) continue;
        if (kind != KindManagedAlways)
        {
            float t0 = 0.0f, t1 = length;
            if (!slab(ox, dx, px, ix, row.min.x, row.max.x, t0, t1)
                || !slab(oy, dy, py, iy, row.min.y, row.max.y, t0, t1)
                || !slab(oz, dz, pz, iz, row.min.z, row.max.z, t0, t1)) continue;
        }
        if (kind != KindMesh)
        {
            events[written++] = {i, EventManaged, 0.0f, -1};
            continue;
        }
        const V3 localOrigin = point3x4(row.m, origin);
        const V3 localEnd = point3x4(row.m, end);
        float u;
        int32_t tri;
        if (!bvhRaycast(*row.mesh, localOrigin, sub(localEnd, localOrigin), backfaces != 0, u, tri)) continue;
        events[written++] = {i, EventMeshHit, u, tri};
    }
    return written;
}
