#include "kachinco_native.h"
#include <cstdio>
#include <cstdlib>
#include <vector>
#include <random>
#include <algorithm>
#include <cstring>
#include <limits>
#define CHECK(x) do{if(!(x)){std::fprintf(stderr,"warp GPU line %d: %s [%s]\n",__LINE__,#x,kn_frame_warp_gpu_diagnostic());std::abort();}}while(false)
int main(){
    kn_frame_warp_gpu* gpu=nullptr;
    int result=kn_frame_warp_gpu_create(256ULL*1024*1024,1,&gpu);
    if(result!=KN_OK){std::printf("Software compute validation unavailable: %s\n",kn_frame_warp_gpu_diagnostic());CHECK(!std::getenv("KACHINCO_REQUIRE_WARP_GPU_TESTS"));return 0;}
    std::printf("Compute parity device: %s (software validation only)\n",kn_frame_warp_gpu_device(gpu));
    std::mt19937 random(138);unsigned maximum_error=0;
    for(int trial=0;trial<70;++trial){
        int w=trial%3==0?31:trial%3==1?64:127,h=trial%3==0?17:trial%3==1?32:63;
        uint32_t bytes=static_cast<uint32_t>(w*h*4);std::vector<uint8_t> source(bytes),depth(bytes),mask(bytes),actual(bytes,37),expected(bytes);
        for(uint32_t i=0;i<bytes;++i){source[i]=static_cast<uint8_t>(random());depth[i]=static_cast<uint8_t>(random());mask[i]=static_cast<uint8_t>(random());}
        for(uint32_t i=0;i<bytes;i+=4)if((i/4)%5==0)mask[i]=0;
        kn_frame_warp p{.5,.03,-.05,.02,.008,trial%2?64.0:-.75,trial%2?-64.0:1.25,.37,.1};
        const uint8_t* d=depth.data();const uint8_t* m=mask.data();
        if(trial%7==0)p={.5,0,0,0,0,0,0,1,.25};
        if(trial%7==1)std::fill(mask.begin(),mask.end(),0);
        if(trial%7==2){d=nullptr;p.depth_x=p.depth_y=0;}
        if(trial%7==3)m=nullptr;
        if(trial%7==4){p.depth_x=.25;p.depth_y=-.25;p.local_x=-.25;p.local_y=.25;}
        int64_t tick=trial==69?INT64_MAX:static_cast<int64_t>(trial)*KN_TICKS_PER_SECOND/13;
        CHECK(kn_frame_warp_rows(expected.data(),source.data(),d,m,bytes,w,h,&p,tick,0,h)==KN_OK);
        CHECK(kn_frame_warp_gpu_render(gpu,source.data(),d,m,bytes,w,h,&p,tick,actual.data())==KN_OK);
        for(uint32_t i=0;i<bytes;++i){auto error=static_cast<unsigned>(std::abs(static_cast<int>(expected[i])-actual[i]));maximum_error=std::max(maximum_error,error);CHECK(error<=1);}
        if(trial%7==0||trial%7==1)CHECK(actual==source);
        auto repeated=actual;
        CHECK(kn_frame_warp_gpu_render(gpu,source.data(),d,m,bytes,w,h,&p,tick,actual.data())==KN_OK&&actual==repeated);
        source[4]^=127;depth[5]^=127;mask[8]^=127; // Same-size input updates must invalidate retained uploads.
        CHECK(kn_frame_warp_rows(expected.data(),source.data(),d,m,bytes,w,h,&p,tick,0,h)==KN_OK);
        CHECK(kn_frame_warp_gpu_render(gpu,source.data(),d,m,bytes,w,h,&p,tick,actual.data())==KN_OK);
        for(uint32_t i=0;i<bytes;++i)CHECK(std::abs(static_cast<int>(expected[i])-actual[i])<=1);
        CHECK(kn_frame_warp_gpu_bytes(gpu)<=256ULL*1024*1024);
        p.frequency_hz=std::numeric_limits<double>::quiet_NaN();actual.assign(bytes,37);
        CHECK(kn_frame_warp_gpu_render(gpu,source.data(),d,m,bytes,w,h,&p,tick,actual.data())==KN_INVALID_ARGUMENT);
        CHECK(std::all_of(actual.begin(),actual.end(),[](uint8_t v){return v==37;}));
    }
    std::printf("Maximum CPU/compute channel error: %u\n",maximum_error);
    kn_frame_warp_gpu_destroy(gpu);gpu=nullptr;
    CHECK(kn_frame_warp_gpu_create(1024,1,&gpu)==KN_OK);
    std::vector<uint8_t> big(32*32*4,255),out(big.size(),37);kn_frame_warp p{.5,0,0,.01,0,1,1,1,.25};
    CHECK(kn_frame_warp_gpu_render(gpu,big.data(),nullptr,nullptr,static_cast<uint32_t>(big.size()),32,32,&p,0,out.data())==KN_GPU_BUDGET);
    CHECK(std::all_of(out.begin(),out.end(),[](uint8_t v){return v==37;}));
    CHECK(kn_frame_warp_gpu_bytes(gpu)<=1024);kn_frame_warp_gpu_destroy(gpu);
    CHECK(kn_frame_warp_gpu_create(0,0,&gpu)==KN_INVALID_ARGUMENT&&gpu==nullptr);
    CHECK(kn_frame_warp_gpu_create(256ULL*1024*1024,2,&gpu)==KN_INVALID_ARGUMENT&&gpu==nullptr);
    kn_frame_warp_gpu_destroy(nullptr);
}
