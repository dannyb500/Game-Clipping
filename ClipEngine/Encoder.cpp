#include "Encoder.h"
#include <strmif.h>
#include <codecapi.h>
#include <mferror.h>
#include <cstdio>

#pragma comment(lib, "mfplat.lib")
#pragma comment(lib, "mfuuid.lib")

bool Encoder::Init(ID3D11Device* device, int width, int height, int fps, int bitrate, PacketCallback onPacket)
{
    m_onPacket = onPacket;

    HRESULT hr = MFStartup(MF_VERSION);
    if (FAILED(hr)) { printf("[encode] MFStartup failed 0x%08X\n", hr); return false; }

    // 1. Let Media Foundation use our D3D11 device
    hr = MFCreateDXGIDeviceManager(&m_resetToken, &m_devManager);
    if (SUCCEEDED(hr)) hr = m_devManager->ResetDevice(device, m_resetToken);
    if (FAILED(hr)) { printf("[encode] device manager failed 0x%08X\n", hr); return false; }

    // 2. Find a hardware encoder that takes NV12 and produces H.264
    MFT_REGISTER_TYPE_INFO inInfo = { MFMediaType_Video, MFVideoFormat_NV12 };
    MFT_REGISTER_TYPE_INFO outInfo = { MFMediaType_Video, MFVideoFormat_H264 };
    IMFActivate** activates = nullptr;
    UINT32 count = 0;
    hr = MFTEnumEx(MFT_CATEGORY_VIDEO_ENCODER,
        MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER,
        &inInfo, &outInfo, &activates, &count);
    if (FAILED(hr) || count == 0) { printf("[encode] no hardware H.264 encoder found\n"); return false; }

    WCHAR* name = nullptr;
    UINT32 nameLen = 0;
    if (SUCCEEDED(activates[0]->GetAllocatedString(MFT_FRIENDLY_NAME_Attribute, &name, &nameLen)))
    {
        wprintf(L"[encode] using %s\n", name);
        CoTaskMemFree(name);
    }
    hr = activates[0]->ActivateObject(IID_PPV_ARGS(&m_mft));
    for (UINT32 i = 0; i < count; i++) activates[i]->Release();
    CoTaskMemFree(activates);
    if (FAILED(hr)) { printf("[encode] ActivateObject failed 0x%08X\n", hr); return false; }

    // 3. Unlock async mode and give it the GPU device
    ComPtr<IMFAttributes> attrs;
    m_mft->GetAttributes(&attrs);
    attrs->SetUINT32(MF_TRANSFORM_ASYNC_UNLOCK, TRUE);
    attrs->SetUINT32(MF_LOW_LATENCY, TRUE);

    hr = m_mft->ProcessMessage(MFT_MESSAGE_SET_D3D_MANAGER, reinterpret_cast<ULONG_PTR>(m_devManager.Get()));
    if (FAILED(hr)) { printf("[encode] SET_D3D_MANAGER failed 0x%08X\n", hr); return false; }

    if (m_mft->GetStreamIDs(1, &m_inId, 1, &m_outId) == E_NOTIMPL) { m_inId = 0; m_outId = 0; }

    // 4. Encoder settings: keyframe every 2 seconds, constant bitrate
    ComPtr<ICodecAPI> codec;
    if (SUCCEEDED(m_mft.As(&codec)))
    {
        VARIANT v = {};
        v.vt = VT_UI4;
        v.ulVal = eAVEncCommonRateControlMode_CBR;
        codec->SetValue(&CODECAPI_AVEncCommonRateControlMode, &v);
        v.ulVal = bitrate;
        codec->SetValue(&CODECAPI_AVEncCommonMeanBitRate, &v);
        v.ulVal = fps * 2;
        codec->SetValue(&CODECAPI_AVEncMPVGOPSize, &v);
    }

    // 5. Output format: H.264
    ComPtr<IMFMediaType> outType;
    MFCreateMediaType(&outType);
    outType->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
    outType->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_H264);
    outType->SetUINT32(MF_MT_AVG_BITRATE, bitrate);
    MFSetAttributeSize(outType.Get(), MF_MT_FRAME_SIZE, width, height);
    MFSetAttributeRatio(outType.Get(), MF_MT_FRAME_RATE, fps, 1);
    MFSetAttributeRatio(outType.Get(), MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
    outType->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
    outType->SetUINT32(MF_MT_MPEG2_PROFILE, eAVEncH264VProfile_High);
    hr = m_mft->SetOutputType(m_outId, outType.Get(), 0);
    if (FAILED(hr)) { printf("[encode] SetOutputType failed 0x%08X\n", hr); return false; }

    // 6. Input format: pick NV12 from the formats it offers
    hr = MF_E_INVALIDMEDIATYPE;
    for (DWORD i = 0; ; i++)
    {
        ComPtr<IMFMediaType> t;
        if (FAILED(m_mft->GetInputAvailableType(m_inId, i, &t))) break;
        GUID sub;
        t->GetGUID(MF_MT_SUBTYPE, &sub);
        if (sub == MFVideoFormat_NV12)
        {
            MFSetAttributeSize(t.Get(), MF_MT_FRAME_SIZE, width, height);
            MFSetAttributeRatio(t.Get(), MF_MT_FRAME_RATE, fps, 1);
            hr = m_mft->SetInputType(m_inId, t.Get(), 0);
            break;
        }
    }
    if (FAILED(hr)) { printf("[encode] SetInputType failed 0x%08X\n", hr); return false; }

    // 7. Does the encoder give us output samples, or do we provide them?
    MFT_OUTPUT_STREAM_INFO info = {};
    m_mft->GetOutputStreamInfo(m_outId, &info);
    m_providesSamples = (info.dwFlags & (MFT_OUTPUT_STREAM_PROVIDES_SAMPLES |
        MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES)) != 0;
    m_outSize = info.cbSize;

    // 8. Start streaming
    m_mft.As(&m_events);
    m_mft->ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0);
    m_mft->ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0);

    m_running = true;
    m_thread = std::thread(&Encoder::EventLoop, this);
    printf("[encode] ready: %dx%d @ %d fps, %d kbps\n", width, height, fps, bitrate / 1000);
    return true;
}

void Encoder::Submit(ID3D11Texture2D* nv12, LONGLONG time, LONGLONG duration)
{
    dbgSubmitted++;
    std::lock_guard<std::mutex> guard(m_lock);
    if (m_queue.size() >= 4) m_queue.pop_front(); // encoder falling behind: drop the oldest
    m_queue.push_back({ nv12, time, duration });
}

// Runs on its own thread: answers the encoder's "need input" / "have output" events
void Encoder::EventLoop()
{
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    while (m_running)
    {
        ComPtr<IMFMediaEvent> ev;
        HRESULT hr = m_events->GetEvent(MF_EVENT_FLAG_NO_WAIT, &ev);

        if (hr == MF_E_NO_EVENTS_AVAILABLE)
        {
            if (!FeedOne()) Sleep(1); // nothing to do right now
            continue;
        }
        if (FAILED(hr)) { printf("[encode] GetEvent failed 0x%08X\n", hr); break; }

        MediaEventType type;
        ev->GetType(&type);
        if (type == METransformNeedInput) { dbgNeedInput++; m_needInput++; FeedOne(); }
        else if (type == METransformHaveOutput) { dbgHaveOutput++; DrainOutput(); }
    }
    CoUninitialize();
}

// Gives the encoder one queued frame, if it has asked for one
bool Encoder::FeedOne()
{
    if (m_needInput == 0) return false;

    Pending p;
    {
        std::lock_guard<std::mutex> guard(m_lock);
        if (m_queue.empty()) return false;
        p = std::move(m_queue.front());
        m_queue.pop_front();
    }

    // Wrap the GPU texture in a Media Foundation sample
    ComPtr<IMFMediaBuffer> buffer;
    HRESULT hr = MFCreateDXGISurfaceBuffer(__uuidof(ID3D11Texture2D), p.tex.Get(), 0, FALSE, &buffer);
    if (FAILED(hr)) { printf("[encode] surface buffer failed 0x%08X\n", hr); return false; }

    ComPtr<IMFSample> sample;
    MFCreateSample(&sample);
    sample->AddBuffer(buffer.Get());
    sample->SetSampleTime(p.time);
    sample->SetSampleDuration(p.duration);

    hr = m_mft->ProcessInput(m_inId, sample.Get(), 0);
    if (SUCCEEDED(hr)) dbgFed++;
    else printf("[encode] ProcessInput failed 0x%08X\n", hr);

    m_needInput--;
    return true;
}

// Collects one finished packet from the encoder
void Encoder::DrainOutput()
{
    MFT_OUTPUT_DATA_BUFFER out = {};
    out.dwStreamID = m_outId;

    ComPtr<IMFSample> ownSample;
    if (!m_providesSamples)
    {
        MFCreateSample(&ownSample);
        ComPtr<IMFMediaBuffer> b;
        MFCreateMemoryBuffer(m_outSize ? m_outSize : 4 * 1024 * 1024, &b);
        ownSample->AddBuffer(b.Get());
        out.pSample = ownSample.Get();
    }

    DWORD status = 0;
    HRESULT hr = m_mft->ProcessOutput(0, 1, &out, &status);
    if (out.pEvents) out.pEvents->Release();

    if (hr == MF_E_TRANSFORM_STREAM_CHANGE)
    {
        // Some encoders ask to confirm the output format once streaming starts
        ComPtr<IMFMediaType> t;
        if (SUCCEEDED(m_mft->GetOutputAvailableType(m_outId, 0, &t)))
            m_mft->SetOutputType(m_outId, t.Get(), 0);
        return;
    }
    if (FAILED(hr)) { printf("[encode] ProcessOutput failed 0x%08X\n", hr); return; }

    IMFSample* sample = out.pSample;
    EncodedPacket pkt;
    sample->GetSampleTime(&pkt.time);
    sample->GetSampleDuration(&pkt.duration);
    UINT32 clean = 0;
    sample->GetUINT32(MFSampleExtension_CleanPoint, &clean);
    pkt.keyframe = clean != 0;

    ComPtr<IMFMediaBuffer> contiguous;
    if (SUCCEEDED(sample->ConvertToContiguousBuffer(&contiguous)))
    {
        BYTE* data = nullptr;
        DWORD len = 0;
        if (SUCCEEDED(contiguous->Lock(&data, nullptr, &len)))
        {
            pkt.data.assign(data, data + len);
            contiguous->Unlock();
        }
    }

    if (m_providesSamples) sample->Release(); // samples the encoder gave us are ours to release

    if (m_onPacket && !pkt.data.empty()) m_onPacket(std::move(pkt));
}

void Encoder::Shutdown()
{
    if (!m_running) return;
    m_running = false;
    if (m_thread.joinable()) m_thread.join();

    if (m_mft)
    {
        m_mft->ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0);
        m_mft->ProcessMessage(MFT_MESSAGE_NOTIFY_END_STREAMING, 0);
        ComPtr<IMFShutdown> sd;
        if (SUCCEEDED(m_mft.As(&sd))) sd->Shutdown();
    }
    m_events.Reset();
    m_mft.Reset();
    m_devManager.Reset();
    MFShutdown();
    printf("[encode] stopped\n");
}