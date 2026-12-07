#include "WindowCapture.h"
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <algorithm>
#include <cstdio>

#pragma comment(lib, "windowsapp.lib")

namespace wgc = winrt::Windows::Graphics::Capture;
namespace wgx = winrt::Windows::Graphics::DirectX;

bool WindowCapture::Init(ID3D11Device* device, HWND window, bool hdr)
{
    m_closed = false;   // (Init can be called again after Close)
    try
    {
        if (!wgc::GraphicsCaptureSession::IsSupported())
        {
            printf("[wincap] window capture isn't supported on this PC\n");
            return false;
        }

        // 1. Wrap our D3D11 device so the WinRT capture API can use it
        ComPtr<IDXGIDevice> dxgi;
        if (FAILED(device->QueryInterface(IID_PPV_ARGS(&dxgi)))) return false;
        winrt::com_ptr<::IInspectable> inspectable;
        winrt::check_hresult(CreateDirect3D11DeviceFromDXGIDevice(dxgi.Get(), inspectable.put()));
        m_device = inspectable.as<wgx::Direct3D11::IDirect3DDevice>();

        // 2. What to capture: this window
        auto interop = winrt::get_activation_factory<wgc::GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        winrt::check_hresult(interop->CreateForWindow(window, winrt::guid_of<wgc::GraphicsCaptureItem>(),
                                                      winrt::put_abi(m_item)));

        // 3. Frames arrive in a small pool of textures (16-bit float when the screen is HDR)
        m_format = hdr ? wgx::DirectXPixelFormat::R16G16B16A16Float : wgx::DirectXPixelFormat::B8G8R8A8UIntNormalized;
        m_size = m_item.Size();
        m_pool = wgc::Direct3D11CaptureFramePool::CreateFreeThreaded(m_device, m_format, 2, m_size);
        m_session = m_pool.CreateCaptureSession(m_item);

        // No yellow "being captured" border (Windows 11; older versions ignore this)
        try { m_session.IsBorderRequired(false); } catch (...) {}

        m_closedToken = m_item.Closed([this](auto&&, auto&&) { m_closed = true; });
        m_session.StartCapture();

        printf("[wincap] capturing the game window, %dx%d%s\n", m_size.Width, m_size.Height, hdr ? ", HDR" : "");
        return true;
    }
    catch (winrt::hresult_error const& e)
    {
        printf("[wincap] start failed 0x%08X: %ls\n", (unsigned)e.code(), e.message().c_str());
        Close();
        return false;
    }
}

HRESULT WindowCapture::TryGetFrame(ComPtr<ID3D11Texture2D>& texture, UINT& width, UINT& height)
{
    if (!m_pool) return E_FAIL;
    try
    {
        auto frame = m_pool.TryGetNextFrame();
        if (!frame) return S_FALSE;

        // The frame's GPU texture
        auto access = frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
        winrt::check_hresult(access->GetInterface(IID_PPV_ARGS(texture.ReleaseAndGetAddressOf())));

        // The picture can be smaller than the texture (the window just shrank)
        auto content = frame.ContentSize();
        D3D11_TEXTURE2D_DESC d;
        texture->GetDesc(&d);
        width  = (std::min)((UINT)content.Width,  d.Width);
        height = (std::min)((UINT)content.Height, d.Height);

        // Window changed size: make the pool match, for the next frames
        if (content.Width != m_size.Width || content.Height != m_size.Height)
        {
            m_size = content;
            m_pool.Recreate(m_device, m_format, 2, m_size);
        }
        return (width > 0 && height > 0) ? S_OK : S_FALSE;
    }
    catch (...)
    {
        return E_FAIL;
    }
}

void WindowCapture::Close()
{
    try
    {
        if (m_item && m_closedToken) m_item.Closed(m_closedToken);
        if (m_session) m_session.Close();
        if (m_pool) m_pool.Close();
    }
    catch (...) {}
    m_closedToken = {};
    m_session = nullptr;
    m_pool = nullptr;
    m_item = nullptr;
    m_device = nullptr;
}
