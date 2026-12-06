#pragma once
#include "Encoder.h"
#include "AudioEncoder.h"
#include <vector>

// Writes already-encoded packets into an MP4 file (no re-encoding).
// video[startIndex] must be a keyframe. Audio is optional (pass an empty list or null type).
HRESULT WriteMp4(const wchar_t* path,
    const std::vector<EncodedPacket>& video, size_t startIndex,
    const std::vector<AudioPacket>& audio, IMFMediaType* audioType,
    int width, int height, int fps, int bitrate);