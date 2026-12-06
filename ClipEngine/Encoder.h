#pragma once
#include <d3d11.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mftransform.h>
#include <wrl/client.h>
#include <vector>
#include <deque>
#include <mutex>
#include <thread>
#include <atomic>
#include <functional>
#include <cstdint>

using Microsoft::WRL::ComPtr;

// One compressed chunk of video coming out of the encoder
struct EncodedPacket
{
    std::vector<uint8_t> data;
    LONGLONG time = 0;       // in 100-nanosecond units (10,000,000 = 1 second)
    LONGLONG duration = 0;
    bool keyframe = false;   // a full image; clips must start on one of these
};

class Encoder
{
public:
    using PacketCallback = std::function<void(EncodedPacket&&)>;
    std::atomic<int> dbgSubmitted = 0, dbgNeedInput = 0, dbgFed = 0, dbgHaveOutput = 0;
    bool Init(ID3D11Device* device, int width, int height, int fps, int bitrate, PacketCallback onPacket);
    void Submit(ID3D11Texture2D* nv12, LONGLONG time, LONGLONG duration);
    void Shutdown();
    ~Encoder() { Shutdown(); }

private:
    void EventLoop();
    bool FeedOne();
    void DrainOutput();

    struct Pending { ComPtr<ID3D11Texture2D> tex; LONGLONG time = 0, duration = 0; };

    ComPtr<IMFTransform>           m_mft;
    ComPtr<IMFMediaEventGenerator> m_events;
    ComPtr<IMFDXGIDeviceManager>   m_devManager;
    UINT  m_resetToken = 0;
    DWORD m_inId = 0, m_outId = 0;
    bool  m_providesSamples = false;
    DWORD m_outSize = 0;
    int   m_needInput = 0;

    PacketCallback      m_onPacket;
    std::mutex          m_lock;
    std::deque<Pending> m_queue;
    std::thread         m_thread;
    std::atomic<bool>   m_running = false;
};