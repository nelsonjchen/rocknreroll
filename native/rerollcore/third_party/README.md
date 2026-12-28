# Third-party code in rerollcore

## pl_mpeg.h

MPEG-1 video decoder by Dominic Szablewski, <https://github.com/phoboslab/pl_mpeg>,
licensed under MIT (`SPDX-License-Identifier: MIT` in the header). It plays
REROLL's .usm films (`../rerollcore_movie.cpp`).

The upstream file as downloaded on 2026-11-18 has SHA-256
`3a8cb30c83c2a1147719c30fe0c8b93da2987aa43140077c575b39aaa75fc2c9`. `pl_mpeg-rocknreroll.patch` is the full diff
to the vendored copy. Each change is marked `rocknreroll` in the source:

- Slices stop at the next start code, as in ffmpeg. CRI's encoder leaves the
  trailing macroblocks of some B-pictures uncoded. Unbounded, the macroblock
  loop read on through the next sequence header and swallowed the following
  picture (56 of event_op's 1799 frames).
- The held reference frame is flushed at the end of the stream even when the
  stream ends on B-pictures.
- 11-bit intra DC precision for TMPGEnc streams (`\0TMPGEXS\0` in the user
  data, which every REROLL film carries): DC predictor reset 1024, DC scale
  1, and MPEG-2's DC size codes 9-11. ffmpeg's mpeg12dec does the same.
  Without it every frame decodes to garbage.

With these changes all 48 films decode to ffmpeg's frame counts, and luma
matches ffmpeg's to within IDCT rounding (mean absolute difference about 0.01).

MIT licence:

    Copyright (c) Dominic Szablewski

    Permission is hereby granted, free of charge, to any person obtaining a copy
    of this software and associated documentation files (the "Software"), to deal
    in the Software without restriction, including without limitation the rights
    to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
    copies of the Software, and to permit persons to whom the Software is
    furnished to do so, subject to the following conditions:

    The above copyright notice and this permission notice shall be included in all
    copies or substantial portions of the Software.

    THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
    IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
    FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
    AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
    LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
    OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
    SOFTWARE.
