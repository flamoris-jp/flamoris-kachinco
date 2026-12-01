#include "frame_warp.hpp"
#include <algorithm>
#include <cstring>

namespace {
constexpr double tau=6.28318530717958647692;
uint8_t byte(double x) noexcept {return static_cast<uint8_t>(std::clamp(std::round(x),0.0,255.0));}
void sample(uint8_t* dst,const uint8_t* src,int32_t width,int32_t height,double x,double y) noexcept {
    x=std::clamp(x,0.0,static_cast<double>(width-1));
    y=std::clamp(y,0.0,static_cast<double>(height-1));
    const auto x0=static_cast<int32_t>(x),y0=static_cast<int32_t>(y);
    const auto x1=std::min(x0+1,width-1),y1=std::min(y0+1,height-1);
    const double fx=x-x0,fy=y-y0;
    const double weights[]={(1-fx)*(1-fy),fx*(1-fy),(1-fx)*fy,fx*fy};
    const uint8_t* pixels[]={src+(static_cast<size_t>(y0)*width+x0)*4,src+(static_cast<size_t>(y0)*width+x1)*4,
        src+(static_cast<size_t>(y1)*width+x0)*4,src+(static_cast<size_t>(y1)*width+x1)*4};
    double a=0,r=0,g=0,b=0;
    for(int i=0;i<4;++i) {
        const double alpha=pixels[i][3]*weights[i];
        a+=alpha;r+=pixels[i][0]*alpha;g+=pixels[i][1]*alpha;b+=pixels[i][2]*alpha;
    }
    if(a==0) {std::memset(dst,0,4);return;}
    dst[0]=byte(r/a);dst[1]=byte(g/a);dst[2]=byte(b/a);dst[3]=byte(a);
}
}

int32_t KN_CALL kn_frame_warp_rows(uint8_t* output,const uint8_t* source,const uint8_t* depth,const uint8_t* mask,
    uint32_t size,int32_t width,int32_t height,const kn_frame_warp* p,int64_t source_tick,
    int32_t first_row,int32_t row_count) noexcept {
    if(!output||!source||output==source||output==depth||output==mask||!p||width<=0||height<=0||source_tick<0||
        static_cast<uint64_t>(width)*static_cast<uint32_t>(height)*4!=size||size>256*1024*1024||
        first_row<0||first_row>height||row_count<0||row_count>height-first_row||!kn_warp::valid(*p)||
        (!depth&&(p->depth_x!=0||p->depth_y!=0))) return KN_INVALID_ARGUMENT;
    const double q=std::remainder(p->frequency_hz*(static_cast<double>(source_tick)/KN_TICKS_PER_SECOND)+p->phase_turns,1.0);
    const double global=std::sin(tau*q);
    const bool identity=(p->depth_x==0&&p->depth_y==0&&p->local_x==0&&p->local_y==0)||
        (global==0&&p->spatial_x==0&&p->spatial_y==0);
    if(identity) {
        const size_t offset=static_cast<size_t>(first_row)*width*4;
        std::memcpy(output+offset,source+offset,static_cast<size_t>(row_count)*width*4);
        return KN_OK;
    }
    for(int32_t y=first_row;y<first_row+row_count;++y) for(int32_t x=0;x<width;++x) {
        const size_t at=(static_cast<size_t>(y)*width+x)*4;
        const double m=mask?(mask[at]/255.0)*(mask[at+3]/255.0):1;
        if(m==0) {std::memcpy(output+at,source+at,4);continue;}
        const double d=depth?(depth[at]/255.0-p->depth_origin)*global:0;
        const double local=(p->local_x==0&&p->local_y==0)?0:
            std::sin(tau*(q+p->spatial_x*(x+.5)/width+p->spatial_y*(y+.5)/height));
        const double dx=width*m*(p->depth_x*d+p->local_x*local),dy=height*m*(p->depth_y*d+p->local_y*local);
        if(dx==0&&dy==0) std::memcpy(output+at,source+at,4);
        else sample(output+at,source,width,height,x-dx,y-dy);
    }
    return KN_OK;
}
