#include "kachinco_native.h"
#include <array>
#include <cstdlib>
#include <cstdio>
#include <limits>
#define CHECK(x) do {if(!(x)){std::fprintf(stderr,"warp line %d: %s\n",__LINE__,#x);std::abort();}} while(false)
int main() {
    std::array<uint8_t,128> src{},out{},depth{},mask{};
    for(size_t i=0;i<src.size();i+=4) {src[i]=static_cast<uint8_t>((i/4)%8*20);src[i+3]=255;depth[i]=255;depth[i+3]=255;}
    kn_frame_warp p{.5,0,0,0,0,0,0,1,.25};
    auto render=[&](const uint8_t* d,const uint8_t* m){return kn_frame_warp_rows(out.data(),src.data(),d,m,128,8,4,&p,0,0,4);};
    CHECK(render(nullptr,nullptr)==KN_OK&&out==src);
    p.local_x=.25;CHECK(render(nullptr,mask.data())==KN_OK&&out==src);
    p.local_x=0;p.depth_x=.25;p.depth_origin=0;
    CHECK(render(depth.data(),nullptr)==KN_OK&&out[4*4]==src[2*4]&&out[0]==src[0]);
    CHECK(render(nullptr,nullptr)==KN_INVALID_ARGUMENT);
    for(size_t i=0;i<mask.size();i+=4) {mask[i]=255;mask[i+3]=(i/4)%8<4?0:255;}
    CHECK(render(depth.data(),mask.data())==KN_OK);
    for(size_t i=0;i<src.size();i+=4)if((i/4)%8<4)CHECK(out[i]==src[i]);
    const auto expected=out;CHECK(render(depth.data(),mask.data())==KN_OK&&out==expected);
    CHECK(kn_frame_warp_rows(src.data(),src.data(),nullptr,nullptr,128,8,4,&p,0,0,4)==KN_INVALID_ARGUMENT);
    CHECK(kn_frame_warp_rows(out.data(),src.data(),depth.data(),nullptr,127,8,4,&p,0,0,4)==KN_INVALID_ARGUMENT);
    CHECK(kn_frame_warp_rows(out.data(),src.data(),depth.data(),nullptr,128,8,4,&p,-1,0,4)==KN_INVALID_ARGUMENT);
    CHECK(kn_frame_warp_rows(out.data(),src.data(),depth.data(),nullptr,128,8,4,&p,0,3,2)==KN_INVALID_ARGUMENT);
    CHECK(kn_frame_warp_rows(out.data(),src.data(),depth.data(),nullptr,128,8,4,&p,0,4,0)==KN_OK);
    p.frequency_hz=std::numeric_limits<double>::quiet_NaN();CHECK(render(depth.data(),nullptr)==KN_INVALID_ARGUMENT);
    // Fractional sampling must not bleed the color of a transparent neighbor.
    uint8_t alpha_src[]={255,0,0,255,0,0,255,0},alpha_out[8]{};
    p={0,0,0,.25,0,0,0,0,.25};
    CHECK(kn_frame_warp_rows(alpha_out,alpha_src,nullptr,nullptr,8,2,1,&p,0,0,1)==KN_OK);
    CHECK(alpha_out[0]==255&&alpha_out[3]==255&&alpha_out[4]==255&&alpha_out[6]==0&&alpha_out[7]==128);
    // Row batches agree with a full frame and do not touch unrequested rows.
    p={0,.25,0,.1,.1,2,1,.5,.1};out.fill(17);
    CHECK(kn_frame_warp_rows(out.data(),src.data(),depth.data(),nullptr,128,8,4,&p,KN_TICKS_PER_SECOND,1,1)==KN_OK);
    CHECK(out[0]==17&&out[64]==17);
    auto one=out;
    CHECK(kn_frame_warp_rows(out.data(),src.data(),depth.data(),nullptr,128,8,4,&p,KN_TICKS_PER_SECOND,0,4)==KN_OK);
    for(size_t i=32;i<64;++i)CHECK(one[i]==out[i]);
    CHECK(kn_frame_warp_rows(out.data(),src.data(),depth.data(),nullptr,128,8,4,&p,INT64_MAX,0,4)==KN_OK);
}
