#include "Capture.h"
#include <d3d10.h>
#include <vector>
#include <cstdio>

#pragma comment(lib, "d3d11.lib")
#pragma comment(lib, "dxgi.lib")

// Reads Windows' "SDR content brightness" for a monitor, in nits.
// Windows reports it in units where 1000 = 80 nits.
static float QuerySdrWhiteNits(const wchar_t* gdiDeviceName)
{
    UINT32 pathCount = 0, modeCount = 0;
    if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, &pathCount, &modeCount) != ERROR_SUCCESS)
        return 80.0f;

    std::vector<DISPLAYCONFIG_PATH_INFO> paths(pathCount);
    std::vector<DISPLAYCONFIG_MODE_INFO> modes(modeCount);
    if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, &pathCount, paths.data(), &modeCount, modes.data(), nullptr) != ERROR_SUCCESS)
        return 80.0f;

    for (UINT32 i = 0; i < pathCount; i++)
    {
        const auto& p = paths[i];

        // Which monitor is this path? Match it to our DXGI output by name
        DISPLAYCONFIG_SOURCE_DEVICE_NAME src = {};
        src.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
        src.header.size = sizeof(src);
        src.header.adapterId = p.sourceInfo.adapterId;
        src.header.id = p.sourceInfo.id;
        if (DisplayConfigGetDeviceInfo(&src.header) != ERROR_SUCCESS) continue;
        if (wcscmp(src.viewGdiDeviceName, gdiDeviceName) != 0) continue;

        DISPLAYCONFIG_SDR_WHITE_LEVEL white = {};
        white.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL;
        white.header.size = sizeof(white);
        white.header.adapterId = p.targetInfo.adapterId;
        white.header.id = p.targetInfo.id;
        if (DisplayConfigGetDeviceInfo(&white.header) == ERROR_SUCCESS)
            return white.SDRWhiteLevel / 1000.0f * 80.0f;
    }
    return 80.0f;
}

bool Capture::Init(bool duplicate, HMONITOR monitor)
{
    if (!monitor) monitor = MonitorFromPoint(POINT{ 0, 0 }, MONITOR_DEFAULTTOPRIMARY);

    // 1. Find the GPU and output (monitor) that match. On laptops with two GPUs,
    //    each monitor belongs to one of them, so check every GPU.
    ComPtr<IDXGIFactory1> factory;
    if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))) return false;

    ComPtr<IDXGIAdapter1> adapter;
    ComPtr<IDXGIAdapter1> firstAdapter;
    ComPtr<IDXGIOutput>   firstOutput;
    for (UINT a = 0; !m_output; a++)
    {
        ComPtr<IDXGIAdapter1> candidate;
        if (factory->EnumAdapters1(a, &candidate) == DXGI_ERROR_NOT_FOUND) break;
        for (UINT o = 0; ; o++)
        {
            ComPtr<IDXGIOutput> out;
            if (candidate->EnumOutputs(o, &out) == DXGI_ERROR_NOT_FOUND) break;
            if (!firstOutput) { firstAdapter = candidate; firstOutput = out; }
            DXGI_OUTPUT_DESC d;
            out->GetDesc(&d);
            if (d.Monitor == monitor) { adapter = candidate; m_output = out; break; }
        }
    }
    if (!m_output)
    {
        if (!firstOutput) { printf("[capture] no monitor found\n"); return false; }
        adapter = firstAdapter;   // monitor not found (unplugged?): use the first one
        m_output = firstOutput;
    }

    DXGI_OUTPUT_DESC outDesc = {};
    m_output->GetDesc(&outDesc);
    m_deviceName = outDesc.DeviceName;

    // Is HDR on? (HDR desktops use the PQ / BT.2020 colour space)
    m_isHdr = false;
    ComPtr<IDXGIOutput6> output6;
    if (SUCCEEDED(m_output.As(&output6)))
    {
        DXGI_OUTPUT_DESC1 d1 = {};
        output6->GetDesc1(&d1);
        m_isHdr = d1.ColorSpace == DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020;
    }
    RefreshSdrWhite();

    // 2. Create a D3D11 device on that GPU
    UINT flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT;
    HRESULT hr = D3D11CreateDevice(adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, flags,
        nullptr, 0, D3D11_SDK_VERSION, &m_device, nullptr, &m_context);
    if (FAILED(hr)) { printf("[capture] D3D11CreateDevice failed 0x%08X\n", hr); return false; }

    // The encoder uses this device from its own threads
    ComPtr<ID3D10Multithread> mt;
    if (SUCCEEDED(m_device.As(&mt))) mt->SetMultithreadProtected(TRUE);

    m_width  = outDesc.DesktopCoordinates.right - outDesc.DesktopCoordinates.left;
    m_height = outDesc.DesktopCoordinates.bottom - outDesc.DesktopCoordinates.top;

    if (!duplicate)
    {
        // Window capture mode: we only need the GPU device and the monitor's size
        printf("[capture] GPU ready (window mode), monitor %ls %dx%d, HDR %s\n",
            m_deviceName.c_str(), m_width, m_height, m_isHdr ? "on" : "off");
        return true;
    }

    if (!Duplicate()) return false;
    printf("[capture] ready: %ls %dx%d, HDR %s, SDR white %.0f nits\n",
        m_deviceName.c_str(), m_width, m_height, m_isHdr ? "on" : "off", m_sdrWhiteNits);
    return true;
}

// 3. Start duplicating the monitor.
//    Asking for FP16 first means HDR desktops come through at full quality
//    (16-bit float, linear). SDR desktops still come through as 8-bit BGRA.
bool Capture::Duplicate()
{
    m_holdingFrame = false;
    m_dup.Reset();

    HRESULT hr = E_FAIL;
    ComPtr<IDXGIOutput5> output5;
    if (SUCCEEDED(m_output.As(&output5)))
    {
        DXGI_FORMAT formats[] = { DXGI_FORMAT_R16G16B16A16_FLOAT, DXGI_FORMAT_B8G8R8A8_UNORM };
        hr = output5->DuplicateOutput1(m_device.Get(), 0, _countof(formats), formats, &m_dup);
    }
    if (!m_dup) // fallback for older systems
    {
        ComPtr<IDXGIOutput1> output1;
        if (SUCCEEDED(m_output.As(&output1)))
            hr = output1->DuplicateOutput(m_device.Get(), &m_dup);
    }
    if (FAILED(hr) || !m_dup) { printf("[capture] DuplicateOutput failed 0x%08X\n", hr); return false; }

    DXGI_OUTDUPL_DESC desc;
    m_dup->GetDesc(&desc);
    m_width = desc.ModeDesc.Width;
    m_height = desc.ModeDesc.Height;
    return true;
}

bool Capture::Reduplicate()
{
    // HDR may have been switched on/off too
    ComPtr<IDXGIOutput6> output6;
    if (SUCCEEDED(m_output.As(&output6)))
    {
        DXGI_OUTPUT_DESC1 d1 = {};
        output6->GetDesc1(&d1);
        m_isHdr = d1.ColorSpace == DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020;
    }
    RefreshSdrWhite();
    bool ok = Duplicate();
    if (ok) printf("[capture] recording again: %dx%d, HDR %s\n", m_width, m_height, m_isHdr ? "on" : "off");
    return ok;
}

void Capture::RefreshSdrWhite()
{
    m_sdrWhiteNits = QuerySdrWhiteNits(m_deviceName.c_str());
}

HRESULT Capture::AcquireFrame(ComPtr<ID3D11Texture2D>& frame, LONGLONG& qpcTime, UINT timeoutMs)
{
    if (!m_dup) return DXGI_ERROR_ACCESS_LOST;
    if (m_holdingFrame) ReleaseFrame();

    DXGI_OUTDUPL_FRAME_INFO info;
    ComPtr<IDXGIResource> resource;
    HRESULT hr = m_dup->AcquireNextFrame(timeoutMs, &info, &resource);
    if (FAILED(hr)) return hr;   // includes DXGI_ERROR_WAIT_TIMEOUT (nothing changed)

    m_holdingFrame = true;

    // LastPresentTime == 0 means only the mouse moved, not a new image
    if (info.LastPresentTime.QuadPart == 0) return S_FALSE;

    qpcTime = info.LastPresentTime.QuadPart;
    return resource.As(&frame);
}

void Capture::ReleaseFrame()
{
    if (m_holdingFrame && m_dup) m_dup->ReleaseFrame();
    m_holdingFrame = false;
}