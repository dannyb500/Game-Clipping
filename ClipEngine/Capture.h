#pragma once
#include <d3d11.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include <string>

using Microsoft::WRL::ComPtr;

class Capture
{
public:
    // Sets up the GPU and (if duplicate) starts recording 'monitor'.
    // monitor = null means the primary monitor. duplicate = false: GPU only (window capture mode).
    bool Init(bool duplicate = true, HMONITOR monitor = nullptr);

    // Restarts monitor recording on the SAME GPU device, after "access lost"
    // (resolution change, full-screen switch, UAC prompt...). Existing textures stay valid.
    bool Reduplicate();
    // Stops monitor recording but keeps the GPU device (switching to window capture)
    void StopDuplication() { ReleaseFrame(); m_dup.Reset(); }
    HRESULT AcquireFrame(ComPtr<ID3D11Texture2D>& frame, LONGLONG& qpcTime, UINT timeoutMs);
    void ReleaseFrame();

    ID3D11Device* Device()  const { return m_device.Get(); }
    ID3D11DeviceContext* Context() const { return m_context.Get(); }
    int   Width()  const { return m_width; }
    int   Height() const { return m_height; }
    bool  IsHdr()  const { return m_isHdr; }          // is Windows HDR on for this monitor?
    float SdrWhiteNits() const { return m_sdrWhiteNits; } // "SDR content brightness" slider, in nits

    void RefreshSdrWhite();                         // re-read the slider (it can change while running)

private:
    ComPtr<ID3D11Device>           m_device;
    ComPtr<ID3D11DeviceContext>    m_context;
    ComPtr<IDXGIOutputDuplication> m_dup;
    ComPtr<IDXGIOutput>            m_output;            // the monitor being recorded
    bool Duplicate();
    std::wstring m_deviceName;                      // e.g. \\.\DISPLAY1
    int   m_width = 0, m_height = 0;
    bool  m_holdingFrame = false;
    bool  m_isHdr = false;
    float m_sdrWhiteNits = 80.0f;
};