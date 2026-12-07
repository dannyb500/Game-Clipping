#pragma once
#include <windows.h>
#include <thread>
#include <atomic>
#include <mutex>
#include <deque>
#include <string>

// Records a microphone (any recording device Windows lists) with WASAPI.
// Windows converts it to the same format as the game audio (rate and channels),
// and the samples wait in a short queue until the game audio mixes them in.
class MicCapture
{
public:
    // deviceId: Windows' ID for the device, or empty for the default microphone
    bool Start(const std::wstring& deviceId, int sampleRate, int channels);
    void Stop();
    ~MicCapture() { Stop(); }

    // Adds 'frames' frames of mic audio (x gain) into 'mix'. Missing mic audio = silence.
    void MixInto(float* mix, UINT32 frames, float gain);

private:
    void Loop();

    std::wstring       m_deviceId;
    int                m_rate = 48000, m_channels = 2;
    std::thread        m_thread;
    std::atomic<bool>  m_running = false;
    std::atomic<int>   m_state = 0;     // 0 starting, 1 ready, -1 failed
    std::mutex         m_lock;
    std::deque<float>  m_queue;
};
