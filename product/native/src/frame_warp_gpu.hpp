#pragma once
#include "frame_warp.hpp"
#include "pixel_program.hpp"
#include <cstddef>
#include <algorithm>
#include <cstring>
#include <cstdio>
#include <vector>
namespace kn_warp {
inline thread_local char gpu_error[512]{};
inline void note(const char* text) noexcept {std::snprintf(gpu_error,sizeof(gpu_error),"%s",text);}
constexpr uint64_t max_gpu_budget=256ULL*1024*1024;
struct gpu_constants {
    uint32_t width,height,flags,identity;
    double origin,depth_x,depth_y,local_x,local_y,global;
};
static_assert(sizeof(gpu_constants)==64&&offsetof(gpu_constants,origin)==16,"Compute constant layout");
inline bool valid_gpu_input(const uint8_t* src,const uint8_t* depth,const uint8_t* mask,uint32_t size,
    int32_t width,int32_t height,const kn_frame_warp* p,int64_t tick,uint8_t* output) noexcept {
    return src&&output&&output!=src&&output!=depth&&output!=mask&&p&&valid(*p)&&tick>=0&&
        width>0&&height>0&&width<=8192&&height<=8192&&
        static_cast<uint64_t>(width)*static_cast<uint32_t>(height)*4==size&&size<=256*1024*1024&&
        (depth||(p->depth_x==0&&p->depth_y==0));
}
inline gpu_constants prepare(const kn_frame_warp& p,int32_t width,int32_t height,int64_t tick,
    bool depth,bool mask,std::vector<double>& waves) {
    constexpr double tau=6.28318530717958647692;
    const double q=std::remainder(p.frequency_hz*(static_cast<double>(tick)/KN_TICKS_PER_SECOND)+p.phase_turns,1.0);
    const double global=std::sin(tau*q);
    const bool identity=(p.depth_x==0&&p.depth_y==0&&p.local_x==0&&p.local_y==0)||
        (global==0&&p.spatial_x==0&&p.spatial_y==0);
    waves.resize(std::max(static_cast<size_t>(width+height)*2,size_t(512)));
    if(!identity&&(p.local_x!=0||p.local_y!=0)) {
        for(int x=0;x<width;++x) {double a=tau*(q+p.spatial_x*(x+.5)/width);waves[x*2]=std::sin(a);waves[x*2+1]=std::cos(a);}
        for(int y=0;y<height;++y) {double a=tau*(p.spatial_y*(y+.5)/height);size_t at=static_cast<size_t>(width+y)*2;waves[at]=std::sin(a);waves[at+1]=std::cos(a);}
    }
    return {static_cast<uint32_t>(width),static_cast<uint32_t>(height),(depth?1u:0u)|(mask?2u:0u),identity?1u:0u,
        p.depth_origin,p.depth_x,p.depth_y,p.local_x,p.local_y,global};
}
inline gpu_constants program_constants(const kn_pixel_program& p,int64_t tick,std::vector<double>& data) {
    std::fill(data.begin(),data.end(),0.0);
    std::memcpy(data.data(),p.code.data(),p.code.size()*sizeof(p.code[0]));
    return {0,0,4,p.seed,static_cast<double>(p.code.size()),static_cast<double>(p.output),
        0,0,0,static_cast<double>(tick)/KN_TICKS_PER_SECOND};
}
inline uint64_t payload(uint32_t size,int32_t width,int32_t height) noexcept {
    // Four device pixel buffers, three retained uploads, one readback, device/host wave tables, constants.
    return static_cast<uint64_t>(size)*8+std::max(static_cast<uint64_t>(width+height)*16,UINT64_C(4096))*3+64;
}
}
