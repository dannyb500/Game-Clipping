#include "Converter.h"
#include <algorithm>
#include <cstdio>

bool Converter::Init(ID3D11Device* device, int outWidth, int outHeight)
{
    m_device = device;
    m_outW = outWidth;
    m_outH = outHeight;

    ComPtr<ID3D11DeviceContext> ctx;
    device->GetImmediateContext(&ctx);
    if (FAILED(m_device.As(&m_videoDevice)) || FAILED(ctx.As(&m_videoContext)))
    {
        printf("[convert] GPU has no video processing support\n");
        return false;
    }

    HRESULT hr = SetupProcessor(m_outW, m_outH);   // most frames are already the right size
    if (FAILED(hr)) { printf("[convert] CreateVideoProcessor failed 0x%08X\n", hr); return false; }

    printf("[convert] ready, %ux%u\n", m_outW, m_outH);
    return true;
}

// (Re)creates the video processor for frames of inWidth x inHeight
HRESULT Converter::SetupProcessor(UINT inWidth, UINT inHeight)
{
    m_processor.Reset();
    m_enum.Reset();

    D3D11_VIDEO_PROCESSOR_CONTENT_DESC desc = {};
    desc.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
    desc.InputWidth  = inWidth;  desc.InputHeight  = inHeight;
    desc.OutputWidth = m_outW;   desc.OutputHeight = m_outH;
    desc.InputFrameRate  = { 60, 1 };
    desc.OutputFrameRate = { 60, 1 };
    desc.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;

    HRESULT hr = m_videoDevice->CreateVideoProcessorEnumerator(&desc, &m_enum);
    if (SUCCEEDED(hr)) hr = m_videoDevice->CreateVideoProcessor(m_enum.Get(), 0, &m_processor);
    if (FAILED(hr)) return hr;

    // Colour spaces: full-range RGB in -> BT.709 limited-range YUV out (standard for video)
    D3D11_VIDEO_PROCESSOR_COLOR_SPACE inCs = {};
    inCs.Nominal_Range = D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_0_255;
    m_videoContext->VideoProcessorSetStreamColorSpace(m_processor.Get(), 0, &inCs);

    D3D11_VIDEO_PROCESSOR_COLOR_SPACE outCs = {};
    outCs.YCbCr_Matrix = 1; // BT.709
    outCs.Nominal_Range = D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_16_235;
    m_videoContext->VideoProcessorSetOutputColorSpace(m_processor.Get(), &outCs);

    // Don't let the driver "enhance" the image
    m_videoContext->VideoProcessorSetStreamAutoProcessingMode(m_processor.Get(), 0, FALSE);

    // Fit the whole input inside the output, keeping its shape (black bars if needed)
    RECT src = { 0, 0, (LONG)inWidth, (LONG)inHeight };
    double scale = (std::min)((double)m_outW / inWidth, (double)m_outH / inHeight);
    LONG w = (LONG)(inWidth * scale), h = (LONG)(inHeight * scale);
    LONG x = ((LONG)m_outW - w) / 2, y = ((LONG)m_outH - h) / 2;
    RECT dst = { x, y, x + w, y + h };
    m_videoContext->VideoProcessorSetStreamSourceRect(m_processor.Get(), 0, TRUE, &src);
    m_videoContext->VideoProcessorSetStreamDestRect(m_processor.Get(), 0, TRUE, &dst);

    D3D11_VIDEO_COLOR black = {};
    black.YCbCr.Y = 16.0f / 255.0f;   // video black
    black.YCbCr.Cb = 0.5f;
    black.YCbCr.Cr = 0.5f;
    black.YCbCr.A = 1.0f;
    m_videoContext->VideoProcessorSetOutputBackgroundColor(m_processor.Get(), TRUE, &black);

    m_inW = inWidth;
    m_inH = inHeight;
    return S_OK;
}

HRESULT Converter::CreateNV12Texture(ComPtr<ID3D11Texture2D>& out)
{
    D3D11_TEXTURE2D_DESC td = {};
    td.Width = m_outW;
    td.Height = m_outH;
    td.MipLevels = 1;
    td.ArraySize = 1;
    td.Format = DXGI_FORMAT_NV12;
    td.SampleDesc.Count = 1;
    td.Usage = D3D11_USAGE_DEFAULT;
    td.BindFlags = D3D11_BIND_RENDER_TARGET;
    return m_device->CreateTexture2D(&td, nullptr, &out);
}

HRESULT Converter::Convert(ID3D11Texture2D* bgraIn, ID3D11Texture2D* nv12Out)
{
    // Input changed size (game window resized)? Set the processor up for the new size
    D3D11_TEXTURE2D_DESC inDesc;
    bgraIn->GetDesc(&inDesc);
    if (inDesc.Width != m_inW || inDesc.Height != m_inH)
    {
        HRESULT shr = SetupProcessor(inDesc.Width, inDesc.Height);
        if (FAILED(shr)) return shr;
    }

    // "Views" tell the video processor how to read/write each texture
    D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC ivd = {};
    ivd.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
    ComPtr<ID3D11VideoProcessorInputView> inView;
    HRESULT hr = m_videoDevice->CreateVideoProcessorInputView(bgraIn, m_enum.Get(), &ivd, &inView);
    if (FAILED(hr)) return hr;

    D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC ovd = {};
    ovd.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
    ComPtr<ID3D11VideoProcessorOutputView> outView;
    hr = m_videoDevice->CreateVideoProcessorOutputView(nv12Out, m_enum.Get(), &ovd, &outView);
    if (FAILED(hr)) return hr;

    D3D11_VIDEO_PROCESSOR_STREAM stream = {};
    stream.Enable = TRUE;
    stream.pInputSurface = inView.Get();
    return m_videoContext->VideoProcessorBlt(m_processor.Get(), outView.Get(), 0, 1, &stream);
}
