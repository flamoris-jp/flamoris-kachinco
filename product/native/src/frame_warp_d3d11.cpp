#include "frame_warp_gpu.hpp"
#define NOMINMAX
#include <d3d11.h>
#include <d3dcompiler.h>
#include <dxgi.h>
#include <wrl/client.h>
#include <chrono>
#include <thread>
#include <cstring>
#include <memory>
#include <string>
#include <stdexcept>
using Microsoft::WRL::ComPtr;
namespace {
constexpr char shader_source[]=R"hlsl(
StructuredBuffer<uint> Source:register(t0);
StructuredBuffer<uint> Depth:register(t1);
StructuredBuffer<uint> Mask:register(t2);
StructuredBuffer<uint> Waves:register(t3);
RWStructuredBuffer<uint> Result:register(u0);
cbuffer Parameters:register(b0) {
    uint Width,Height,Flags,Identity;
    double Origin,DepthX,DepthY,LocalX,LocalY,Global;
};
uint channel(uint v,uint shift){return (v>>shift)&255u;}
uint quantize(double v){
    precise double scaled=clamp(v+(double)0.5,(double)0,(double)255);
    uint lowBits,highBits;asuint(scaled,lowBits,highBits);
    uint exponent=(highBits>>20)&0x7ffu;
    if(exponent<1023u)return 0u;
    if(exponent>=1031u)return 255u;
    return ((highBits&0xfffffu)|0x100000u)>>(20u-(exponent-1023u));
}

#define PIXEL_FN
#define PIXEL_PRECISE precise
#define PIXEL_EXTRA
#define PIXEL_FLOOR(v) floor(v)
#define PIXEL_SQRT(v) sqrt(v)
#define PIXEL_WORD(i,k) Waves[(i)*8u+(k)]
#define PIXEL_FLOAT(v) asfloat(v)
#define PIXEL_SAMPLE(s,u,v,k) pixel_sample(s,u,v,k)
uint pixel_image(uint slot,uint at) {return slot==0u?Source[at]:slot==1u?Depth[at]:Mask[at];}
float pixel_sample(uint slot,float u,float v,uint ch) {
    precise float x=clamp(u*float(Width)-0.5f,0.0f,float(Width-1u));
    precise float y=clamp(v*float(Height)-0.5f,0.0f,float(Height-1u));
    precise float nx=floor(x+0.5f),ny=floor(y+0.5f);
    if(abs(x-nx)<=0.0009765625f)x=nx;
    if(abs(y-ny)<=0.0009765625f)y=ny;
    uint x0=uint(x),y0=uint(y),x1=min(x0+1u,Width-1u),y1=min(y0+1u,Height-1u);
    precise float fx=x-float(x0),fy=y-float(y0);
    if(fx==0.0f&&fy==0.0f)return float(channel(pixel_image(slot,y0*Width+x0),ch*8u))/255.0f;
    uint at[4]={y0*Width+x0,y0*Width+x1,y1*Width+x0,y1*Width+x1};
    precise float weights[4]={(1.0f-fx)*(1.0f-fy),fx*(1.0f-fy),(1.0f-fx)*fy,fx*fy};
    precise float alpha=0.0f,color=0.0f;
    for(uint j=0u;j<4u;++j){uint pixel=pixel_image(slot,at[j]);precise float a=float(channel(pixel,24u))*weights[j];alpha+=a;color+=float(channel(pixel,ch*8u))*a;}
    precise float value=ch==3u?alpha/255.0f:alpha==0.0f?0.0f:color/alpha/255.0f;
    return value;
}

)hlsl"
#include "pixel_vm_hlsl.hpp"
R"hlsl(
double wave(uint at){return asdouble(Waves[at*2u],Waves[at*2u+1u]);}
[numthreads(8,8,1)]
void main(uint3 id:SV_DispatchThreadID){
    if(id.x>=Width||id.y>=Height)return;
    uint at=id.y*Width+id.x;
    if(Identity!=0u){Result[at]=Source[at];return;}
    precise double m=(double)1;
    if((Flags&2u)!=0u)m=((double)channel(Mask[at],0)/(double)255)*((double)channel(Mask[at],24)/(double)255);
    if(m==0){Result[at]=Source[at];return;}
    precise double d=(double)0;
    if((Flags&1u)!=0u)d=((double)channel(Depth[at],0)/(double)255-Origin)*Global;
    precise double local=(double)0;
    if(LocalX!=0||LocalY!=0){uint col=id.x*2u,row=(Width+id.y)*2u;local=wave(col)*wave(row+1u)+wave(col+1u)*wave(row);}
    precise double dx=(double)Width*m*(DepthX*d+LocalX*local);
    precise double dy=(double)Height*m*(DepthY*d+LocalY*local);
    if(dx==0&&dy==0){Result[at]=Source[at];return;}
    precise double x=clamp((double)id.x-dx,(double)0,(double)(Width-1u));
    precise double y=clamp((double)id.y-dy,(double)0,(double)(Height-1u));
    uint x0=(uint)x,y0=(uint)y,x1=min(x0+1u,Width-1u),y1=min(y0+1u,Height-1u);
    precise double fx=x-(double)x0,fy=y-(double)y0;
    precise double weights[4]={(1-fx)*(1-fy),fx*(1-fy),(1-fx)*fy,fx*fy};
    uint pixels[4]={Source[y0*Width+x0],Source[y0*Width+x1],Source[y1*Width+x0],Source[y1*Width+x1]};
    precise double a=0,r=0,g=0,b=0;
    [unroll]for(int i=0;i<4;++i){precise double alpha=(double)channel(pixels[i],24)*weights[i];a+=alpha;r+=(double)channel(pixels[i],0)*alpha;g+=(double)channel(pixels[i],8)*alpha;b+=(double)channel(pixels[i],16)*alpha;}
    if(a==0){Result[at]=0u;return;}
    Result[at]=quantize(r/a)|(quantize(g/a)<<8u)|(quantize(b/a)<<16u)|(quantize(a)<<24u);
}
[numthreads(8,8,1)]
void pixel_main(uint3 id:SV_DispatchThreadID) {
    if(id.x>=Width||id.y>=Height)return;
    Result[id.y*Width+id.x]=pixel_execute(id.x,id.y,Width,Height,(uint)Origin,(uint)DepthX,(float)Global,Identity);
}
)hlsl";
struct gpu_error {HRESULT value;};
void check(HRESULT hr){if(FAILED(hr))throw gpu_error{hr};}
}
struct kn_frame_warp_gpu {
    ComPtr<ID3D11Device> device;ComPtr<ID3D11DeviceContext> context;ComPtr<ID3D11ComputeShader> shader,pixel_shader;
    ComPtr<ID3D11Buffer> inputs[3],output,waves_buffer,constants,staging;
    ComPtr<ID3D11ShaderResourceView> views[4];ComPtr<ID3D11UnorderedAccessView> target;ComPtr<ID3D11Query> completion;
    std::vector<uint8_t> retained[3];std::vector<double> waves;
    int32_t width=0,height=0;uint64_t budget=0,allocated=64;bool poisoned=false;
    std::string name;
    ~kn_frame_warp_gpu(){if(context){context->ClearState();context->Flush();}}
    void clear_canvas(){
        for(auto& v:views)v.Reset();target.Reset();
        for(auto& b:inputs)b.Reset();output.Reset();waves_buffer.Reset();staging.Reset();
        for(auto& data:retained)std::vector<uint8_t>().swap(data);
        std::vector<double>().swap(waves);allocated=64;width=height=0;
    }
    void make_buffer(UINT bytes,UINT stride,UINT bind,ComPtr<ID3D11Buffer>& buffer){
        D3D11_BUFFER_DESC d{};d.ByteWidth=bytes;d.Usage=D3D11_USAGE_DEFAULT;d.BindFlags=bind;
        d.MiscFlags=D3D11_RESOURCE_MISC_BUFFER_STRUCTURED;d.StructureByteStride=stride;
        check(device->CreateBuffer(&d,nullptr,&buffer));
    }
    void canvas(int32_t w,int32_t h,uint32_t size){
        if(w==width&&h==height)return;
        if(kn_warp::payload(size,w,h)>budget)throw std::length_error("D3D11 frame warp exceeds payload budget.");
        clear_canvas();
        for(int i=0;i<3;++i){make_buffer(size,4,D3D11_BIND_SHADER_RESOURCE,inputs[i]);check(device->CreateShaderResourceView(inputs[i].Get(),nullptr,&views[i]));}
        const UINT wave_bytes=std::max(static_cast<UINT>(w+h)*16,4096u);
        make_buffer(wave_bytes,4,D3D11_BIND_SHADER_RESOURCE,waves_buffer);check(device->CreateShaderResourceView(waves_buffer.Get(),nullptr,&views[3]));
        make_buffer(size,4,D3D11_BIND_UNORDERED_ACCESS,output);check(device->CreateUnorderedAccessView(output.Get(),nullptr,&target));
        D3D11_BUFFER_DESC d{};d.ByteWidth=size;d.Usage=D3D11_USAGE_STAGING;d.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        check(device->CreateBuffer(&d,nullptr,&staging));
        allocated=kn_warp::payload(size,w,h);width=w;height=h;
    }
};
const char* KN_CALL kn_frame_warp_gpu_diagnostic() noexcept {return kn_warp::gpu_error;}
const char* KN_CALL kn_frame_warp_gpu_device(const kn_frame_warp_gpu* p) noexcept {return p?p->name.c_str():"";}
uint64_t KN_CALL kn_frame_warp_gpu_bytes(const kn_frame_warp_gpu* p) noexcept {return p?p->allocated:0;}
void KN_CALL kn_frame_warp_gpu_destroy(kn_frame_warp_gpu* p) noexcept {delete p;}
int32_t KN_CALL kn_frame_warp_gpu_create(uint64_t budget,int32_t software,kn_frame_warp_gpu** output) noexcept {
    if(!output)return KN_INVALID_ARGUMENT;*output=nullptr;kn_warp::note("");
    if(budget<1024||budget>kn_warp::max_gpu_budget||(software!=0&&software!=1))return KN_INVALID_ARGUMENT;
    try {
        auto p=std::make_unique<kn_frame_warp_gpu>();p->budget=budget;
        const D3D_FEATURE_LEVEL requested[]={D3D_FEATURE_LEVEL_11_0};D3D_FEATURE_LEVEL selected{};
        HRESULT hr=D3D11CreateDevice(nullptr,software?D3D_DRIVER_TYPE_WARP:D3D_DRIVER_TYPE_HARDWARE,nullptr,0,requested,1,D3D11_SDK_VERSION,&p->device,&selected,&p->context);
        if(FAILED(hr)){kn_warp::note("D3D11 frame-warp device unavailable.");return KN_GPU_UNSUPPORTED;}
        if(!software){
            ComPtr<IDXGIDevice> gd;ComPtr<IDXGIAdapter> adapter;ComPtr<IDXGIAdapter1> adapter1;DXGI_ADAPTER_DESC1 desc{};
            if(FAILED(p->device.As(&gd))||FAILED(gd->GetAdapter(&adapter))||FAILED(adapter.As(&adapter1))||FAILED(adapter1->GetDesc1(&desc))||(desc.Flags&DXGI_ADAPTER_FLAG_SOFTWARE)){
                kn_warp::note("D3D11 hardware selection returned no physical GPU.");return KN_GPU_UNSUPPORTED;
            }
        }
        D3D11_FEATURE_DATA_DOUBLES doubles{};D3D11_FEATURE_DATA_D3D11_OPTIONS options{};
        if(FAILED(p->device->CheckFeatureSupport(D3D11_FEATURE_DOUBLES,&doubles,static_cast<UINT>(sizeof(doubles))))||!doubles.DoublePrecisionFloatShaderOps||
            FAILED(p->device->CheckFeatureSupport(D3D11_FEATURE_D3D11_OPTIONS,&options,static_cast<UINT>(sizeof(options))))||!options.ExtendedDoublesShaderInstructions){kn_warp::note("D3D11 frame warp requires FP64 arithmetic/division.");return KN_GPU_UNSUPPORTED;}
        ComPtr<ID3DBlob> compiled,errors;
        hr=D3DCompile(shader_source,sizeof(shader_source)-1,"Kachinco.FrameWarp",nullptr,nullptr,"main","cs_5_0",D3DCOMPILE_IEEE_STRICTNESS|D3DCOMPILE_OPTIMIZATION_LEVEL3,0,&compiled,&errors);
        if(FAILED(hr)){if(errors)kn_warp::note(static_cast<const char*>(errors->GetBufferPointer()));check(hr);}
        check(p->device->CreateComputeShader(compiled->GetBufferPointer(),compiled->GetBufferSize(),nullptr,&p->shader));
        D3D11_BUFFER_DESC d{};d.ByteWidth=64;d.Usage=D3D11_USAGE_DEFAULT;d.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
        check(p->device->CreateBuffer(&d,nullptr,&p->constants));D3D11_QUERY_DESC query{};query.Query=D3D11_QUERY_EVENT;check(p->device->CreateQuery(&query,&p->completion));
        p->name=software?"D3D11 software validation / WARP":"D3D11 GPU";
        if(!software){ComPtr<IDXGIDevice> dxgi;ComPtr<IDXGIAdapter> adapter;DXGI_ADAPTER_DESC info{};
            if(SUCCEEDED(p->device.As(&dxgi))&&SUCCEEDED(dxgi->GetAdapter(&adapter))&&SUCCEEDED(adapter->GetDesc(&info))){char name[512]{};WideCharToMultiByte(CP_UTF8,0,info.Description,-1,name,static_cast<int>(sizeof(name)),nullptr,nullptr);p->name+=" / ";p->name+=name;}}
        *output=p.release();return KN_OK;
    }catch(const gpu_error& e){if(!kn_warp::gpu_error[0])std::snprintf(kn_warp::gpu_error,sizeof(kn_warp::gpu_error),"D3D11 frame-warp initialization failed (0x%08x).",static_cast<unsigned>(e.value));return KN_GPU_FAILURE;}
    catch(const std::bad_alloc&){return KN_OUT_OF_MEMORY;}
    catch(const std::exception& e){kn_warp::note(e.what());return KN_GPU_FAILURE;}
}
static int32_t render_compute(kn_frame_warp_gpu* p,const kn_pixel_program* program,const uint8_t* source,const uint8_t* depth,const uint8_t* mask,
    uint32_t size,int32_t width,int32_t height,const kn_frame_warp* parameters,int64_t tick,uint8_t* output) noexcept {
    kn_warp::note("");
    if(!p||!(program?kn_pixel::input(program,source,depth,mask,size,width,height,tick,output):kn_warp::valid_gpu_input(source,depth,mask,size,width,height,parameters,tick,output)))return KN_INVALID_ARGUMENT;
    if(p->poisoned){kn_warp::note("D3D11 warp device is disabled after a GPU failure.");return KN_GPU_FAILURE;}
    try {
        if(program&&!p->pixel_shader) {
            ComPtr<ID3DBlob> compiled,errors;
            auto hr=D3DCompile(shader_source,sizeof(shader_source)-1,"Kachinco.PixelProgram",nullptr,nullptr,"pixel_main","cs_5_0",D3DCOMPILE_IEEE_STRICTNESS|D3DCOMPILE_OPTIMIZATION_LEVEL3,0,&compiled,&errors);
            if(FAILED(hr)){if(errors)kn_warp::note(static_cast<const char*>(errors->GetBufferPointer()));check(hr);}
            check(p->device->CreateComputeShader(compiled->GetBufferPointer(),compiled->GetBufferSize(),nullptr,&p->pixel_shader));
        }
        p->canvas(width,height,size);
        p->waves.resize(std::max(static_cast<size_t>(width+height)*2,size_t(512)));
        auto constants=program?kn_warp::program_constants(*program,tick,p->waves):kn_warp::prepare(*parameters,width,height,tick,depth!=nullptr,mask!=nullptr,p->waves);
        constants.width=static_cast<uint32_t>(width);constants.height=static_cast<uint32_t>(height);
        const uint8_t* data[]={source,depth,mask};
        for(int i=0;i<3;++i)if(data[i]){auto& previous=p->retained[i];if(previous.size()!=size||std::memcmp(previous.data(),data[i],size)!=0){p->context->UpdateSubresource(p->inputs[i].Get(),0,nullptr,data[i],0,0);previous.assign(data[i],data[i]+size);}}
        p->context->UpdateSubresource(p->waves_buffer.Get(),0,nullptr,p->waves.data(),0,0);p->context->UpdateSubresource(p->constants.Get(),0,nullptr,&constants,0,0);
        ID3D11ShaderResourceView* views[]={p->views[0].Get(),p->views[1].Get(),p->views[2].Get(),p->views[3].Get()};ID3D11UnorderedAccessView* target=p->target.Get();ID3D11Buffer* cb=p->constants.Get();
        p->context->CSSetShader(program?p->pixel_shader.Get():p->shader.Get(),nullptr,0);p->context->CSSetConstantBuffers(0,1,&cb);p->context->CSSetShaderResources(0,4,views);p->context->CSSetUnorderedAccessViews(0,1,&target,nullptr);
        p->context->Dispatch((static_cast<UINT>(width)+7)/8,(static_cast<UINT>(height)+7)/8,1);
        ID3D11ShaderResourceView* empty[4]={};ID3D11UnorderedAccessView* no_target=nullptr;p->context->CSSetShaderResources(0,4,empty);p->context->CSSetUnorderedAccessViews(0,1,&no_target,nullptr);
        p->context->CopyResource(p->staging.Get(),p->output.Get());p->context->End(p->completion.Get());p->context->Flush();
        const auto until=std::chrono::steady_clock::now()+std::chrono::seconds(2);
        for(;;){auto hr=p->context->GetData(p->completion.Get(),nullptr,0,D3D11_ASYNC_GETDATA_DONOTFLUSH);if(hr==S_OK)break;check(hr);check(p->device->GetDeviceRemovedReason());if(std::chrono::steady_clock::now()>=until){p->poisoned=true;kn_warp::note("D3D11 frame-warp completion timed out.");return KN_TIMEOUT;}std::this_thread::sleep_for(std::chrono::milliseconds(1));}
        D3D11_MAPPED_SUBRESOURCE mapped{};check(p->context->Map(p->staging.Get(),0,D3D11_MAP_READ,D3D11_MAP_FLAG_DO_NOT_WAIT,&mapped));
        std::memcpy(output,mapped.pData,size);p->context->Unmap(p->staging.Get(),0);return KN_OK;
    }catch(const std::length_error& e){kn_warp::note(e.what());p->poisoned=true;return KN_GPU_BUDGET;}
    catch(const gpu_error& e){p->poisoned=true;std::snprintf(kn_warp::gpu_error,sizeof(kn_warp::gpu_error),"D3D11 frame warp failed (0x%08x).",static_cast<unsigned>(e.value));return KN_GPU_FAILURE;}
    catch(const std::bad_alloc&){p->poisoned=true;return KN_OUT_OF_MEMORY;}
    catch(const std::exception& e){p->poisoned=true;kn_warp::note(e.what());return KN_GPU_FAILURE;}
}

int32_t KN_CALL kn_frame_warp_gpu_render(kn_frame_warp_gpu* p,const uint8_t* source,const uint8_t* depth,const uint8_t* mask,
    uint32_t size,int32_t width,int32_t height,const kn_frame_warp* parameters,int64_t tick,uint8_t* output) noexcept {
    return render_compute(p,nullptr,source,depth,mask,size,width,height,parameters,tick,output);
}
int32_t KN_CALL kn_pixel_program_gpu_render(kn_frame_warp_gpu* gpu,const kn_pixel_program* program,const uint8_t* source,
    const uint8_t* one,const uint8_t* two,uint32_t size,int32_t width,int32_t height,int64_t tick,uint8_t* output) noexcept {
    if(!program)return KN_INVALID_ARGUMENT;
    return render_compute(gpu,program,source,one,two,size,width,height,nullptr,tick,output);
}
