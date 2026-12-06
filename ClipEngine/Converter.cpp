#include "Converter.h"
#include <cstdio>

bool Converter::Init(ID3D11Device* device, int width, int height)
{
    m_device = device;
    m_width = width;
    m_height = height;

    ComPtr<ID3D11DeviceContext> ctx;
    device->GetImmediateContext(&ctx);
    if (FAILED(m_device.As(&m_videoDevice)) || FAILED(ctx.As(&m_videoContext)))
    {
        printf("[convert] GPU has no video processing support\n");
        return false;
    }

    // Describe the job: same size in and out, 60 fps progressive video
    D3D11_VIDEO_PROCESSOR_CONTENT_DESC desc = {};
    desc.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
    desc.InputWidth = width;   desc.InputHeight = height;
    desc.OutputWidth = width;   desc.OutputHeight = height;
    desc.InputFrameRate = { 60, 1 };
    desc.OutputFrameRate = { 60, 1 };
    desc.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;

    HRESULT hr = m_videoDevice->CreateVideoProcessorEnumerator(&desc, &m_enum);
    if (SUCCEEDED(hr)) hr = m_videoDevice->CreateVideoProcessor(m_enum.Get(), 0, &m_processor);
    if (FAILED(hr)) { printf("[convert] CreateVideoProcessor failed 0x%08X\n", hr); return false; }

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

    printf("[convert] ready\n");
    return true;
}

HRESULT Converter::CreateNV12Texture(ComPtr<ID3D11Texture2D>& out)
{
    D3D11_TEXTURE2D_DESC td = {};
    td.Width = m_width;
    td.Height = m_height;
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