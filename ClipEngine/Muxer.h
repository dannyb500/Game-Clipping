#pragma once
#include "Encoder.h"
#include "AudioEncoder.h"
#include <vector>

// One audio track for the MP4 (packets + their AAC format)
struct AudioTrack
{
    std::vector<AudioPacket> packets;
    IMFMediaType* type = nullptr;
};

// Writes already-encoded packets into an MP4 file (no re-encoding).
// video[startIndex] must be a keyframe. Any number of audio tracks; the first one plays by default.
HRESULT WriteMp4(const wchar_t* path,
    const std::vector<EncodedPacket>& video, size_t startIndex,
    const std::vector<AudioTrack>& audio,
    int width, int height, int fps, int bitrate);