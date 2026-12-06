#pragma once
#include <windows.h>

// The current time in 100-nanosecond units, from the same clock (QPC) that
// WASAPI uses for audio timestamps. Video and audio both use this, so they line up.
inline LONGLONG Qpc100ns()
{
    LARGE_INTEGER count, freq;
    QueryPerformanceCounter(&count);
    QueryPerformanceFrequency(&freq);
    return (LONGLONG)((double)count.QuadPart * 10'000'000.0 / (double)freq.QuadPart);
}