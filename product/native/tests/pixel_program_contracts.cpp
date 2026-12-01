#include "kachinco_native.h"
#include "../third_party/nlohmann/json.hpp"
#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <string>
#include <vector>
using json=nlohmann::ordered_json;
#define CHECK(x) do{if(!(x)){std::fprintf(stderr,"pixel line %d: %s\n",__LINE__,#x);std::abort();}}while(false)
static kn_pixel_program* make(const json& d,bool good=true) {
    auto text=d.dump();kn_pixel_program* p=nullptr;
    auto result=kn_pixel_program_create(reinterpret_cast<const uint8_t*>(text.data()),static_cast<uint32_t>(text.size()),&p);
    CHECK((result==KN_OK)==good);CHECK(good||!p);return p;
}
int main() {
    json d={{"format","kachinco-pixel"},{"version",1},{"source","native identity fixture"},{"seed",138},{"inputs",json::array()},
        {"code",{{1,0,0,0,0,0,0,0},{4,0,0,0,0,0,0,0}}},{"output",1}};
    kn_pixel_program* p=make(d);
    constexpr int w=32,h=16,size=w*h*4;
    std::vector<uint8_t> source(size),cpu(size,37),actual(size,37);
    for(int i=0;i<size;++i)source[i]=static_cast<uint8_t>((i*17+i/7)%256);
    CHECK(kn_pixel_program_rows(p,cpu.data(),source.data(),nullptr,nullptr,size,w,h,0,0,h)==KN_OK);
    CHECK(cpu==source); // Includes RGB hidden under zero alpha.
    CHECK(kn_pixel_program_rows(p,cpu.data(),source.data(),nullptr,nullptr,size,w,h,-1,0,h)==KN_INVALID_ARGUMENT);
    CHECK(kn_pixel_program_rows(p,cpu.data(),source.data(),nullptr,nullptr,size,w,h,0,h,1)==KN_INVALID_ARGUMENT);
    CHECK(kn_pixel_program_rows(p,cpu.data(),source.data(),nullptr,nullptr,size,w,h,0,0,0)==KN_OK);
    kn_frame_warp_gpu* gpu=nullptr;
    auto status=kn_frame_warp_gpu_create(256ULL*1024*1024,1,&gpu);
    if(status!=KN_OK)CHECK(!std::getenv("KACHINCO_REQUIRE_WARP_GPU_TESTS"));
    if(gpu) {
        CHECK(kn_pixel_program_gpu_render(gpu,p,source.data(),nullptr,nullptr,size,w,h,0,actual.data())==KN_OK);
        CHECK(actual==source);
        kn_pixel_program_destroy(p);
        // Same-sized different program must replace uploaded instruction words.
        d["code"]={{0,0,0,0,.2,.4,.6,1.0}};d["output"]=0;p=make(d);
        CHECK(kn_pixel_program_rows(p,cpu.data(),source.data(),nullptr,nullptr,size,w,h,INT64_MAX,0,h)==KN_OK);
        CHECK(kn_pixel_program_gpu_render(gpu,p,source.data(),nullptr,nullptr,size,w,h,INT64_MAX,actual.data())==KN_OK);
        CHECK(actual==cpu);CHECK(actual[0]==51&&actual[1]==102&&actual[2]==153&&actual[3]==255);
        CHECK(kn_frame_warp_gpu_bytes(gpu)<=256ULL*1024*1024);
        kn_frame_warp_gpu_destroy(gpu);
    }
    kn_pixel_program_destroy(p);
    auto bad=d;bad["code"][0][4]=1e100;make(bad,false);
    bad=d;bad["code"][0][1]=1;make(bad,false);
    bad=d;bad["output"]=-1;make(bad,false);
    bad=d;bad["inputs"]={"not-a-guid"};make(bad,false);
    bad=d;bad["code"]={{7,0,0,0,0,0,0,0}};make(bad,false);
    bad=d;bad["code"]={{255,0,0,0,0,0,0,0}};make(bad,false);
    auto large=d;large["code"]=json::array();
    for(int i=0;i<128;++i)large["code"].push_back(d["code"][0]);
    p=make(large);
    CHECK(kn_pixel_program_rows(p,cpu.data(),source.data(),nullptr,nullptr,4096u*4096u*4u,4096,4096,0,0,1)==KN_INVALID_ARGUMENT);
    kn_pixel_program_destroy(p);
    if(status==KN_OK) {
        CHECK(kn_frame_warp_gpu_create(1024,1,&gpu)==KN_OK);p=make(d);
        CHECK(kn_pixel_program_gpu_render(gpu,p,source.data(),nullptr,nullptr,size,w,h,0,actual.data())==KN_GPU_BUDGET);
        CHECK(kn_frame_warp_gpu_bytes(gpu)<=1024);
        kn_pixel_program_destroy(p);kn_frame_warp_gpu_destroy(gpu);
    }
    CHECK(kn_pixel_program_create(nullptr,0,&p)==KN_INVALID_ARGUMENT&&p==nullptr);
    kn_pixel_program_destroy(nullptr);
}
