#pragma once
#include <windows.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <wrl/client.h>
#include <thread>
#include <atomic>
#include <functional>
#include <vector>

using Microsoft::WRL::ComPtr;

// Records whatever is playing through the default speakers/headphones (WASAPI loopback).
// When nothing is playing, Windows sends no audio at all, so this class fills those
// gaps with silence. The result is a continuous stream with no holes.
class AudioCapture
{
public:
    // samples: interleaved 32-bit float (L R L R ...), 'frames' = samples per channel
    // time:    when the first sample was played, in 100ns units (same clock as Qpc100ns)
    using Callback = std::function<void(const float* samples, UINT32 frames, LONGLONG time)>;

    bool Start(Callback onSamples);
    void Stop();
    ~AudioCapture() { Stop(); }

    int SampleRate() const { return m_rate; }
    int Channels()   const { return m_channels; }

private:
    void Loop();
    void EmitSilence(LONGLONG upTo);

    Callback           m_callback;
    std::thread        m_thread;
    std::atomic<bool>  m_running = false;
    std::atomic<int>   m_state = 0;      // 0 = starting, 1 = ready, -1 = failed
    int                m_rate = 0, m_channels = 0;
    LONGLONG           m_nextTime = 0;   // where the stream has got up to
    std::vector<float> m_silence;
};