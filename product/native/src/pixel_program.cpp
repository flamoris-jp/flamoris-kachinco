#include "pixel_program.hpp"
#include "editor_domain.hpp"
#include <algorithm>
#include <cmath>
#include <cstring>
#include <memory>
#include <stdexcept>
namespace kn_pixel {
kn_pixel_program parse(const std::string& text) {
    if(text.empty()||text.size()>131072)throw std::invalid_argument("Pixel program size limit.");
    const auto doc=kn_editor::parse(text);
    if(!doc.is_object()||doc.size()!=7||doc.at("format")!="kachinco-pixel"||!doc.at("version").is_number_integer()||doc.at("version")!=1||
        !doc.at("source").is_string()||doc.at("source").get<std::string>().size()>65536||
        !doc.at("seed").is_number_integer()||kn_editor::integer(doc.at("seed"))<0||kn_editor::integer(doc.at("seed"))>UINT32_MAX)
        throw std::invalid_argument("Invalid pixel program header.");
    kn_pixel_program p;p.seed=doc.at("seed").get<uint32_t>();
    const auto& ids=doc.at("inputs");if(!ids.is_array()||ids.size()>2)throw std::invalid_argument("Pixel inputs limit.");
    for(const auto& id:ids)p.inputs.push_back(kn_editor::guid(id));
    const auto& code=doc.at("code");if(!code.is_array()||code.empty()||code.size()>128)throw std::invalid_argument("Pixel instruction limit.");
    unsigned samples=0;
    for(const auto& row:code) {
        if(!row.is_array()||row.size()!=8)throw std::invalid_argument("Pixel instruction width.");
        std::array<uint32_t,8> inst{};
        for(size_t k=0;k<8;++k) {
            if(k>=4&&row.at(0)==0) {
                if(!row[k].is_number())throw std::invalid_argument("Pixel constant.");
                const double n=row[k].get<double>();if(!std::isfinite(n)||std::abs(n)>16384)throw std::invalid_argument("Pixel constant limit.");
                const float f=static_cast<float>(n);std::memcpy(&inst[k],&f,4);
            }else {
                if(!row[k].is_number_integer())throw std::invalid_argument("Pixel integer instruction.");
                const auto n=kn_editor::integer(row[k]);if(n<0||n>UINT32_MAX)throw std::invalid_argument("Pixel integer range.");inst[k]=static_cast<uint32_t>(n);
            }
        }
        const auto op=inst[0];if(op>22)throw std::invalid_argument("Unknown pixel opcode.");
        auto reference=[&](size_t k){if(inst[k]>=p.code.size())throw std::invalid_argument("Pixel register must precede use.");};
        if(op>=4)reference(1);
        if((op>=7&&op<=12)||op==21||op==22)reference(2);
        if(op==6){reference(2);reference(3);reference(4);}
        if(op==22)reference(3);
        if(op==5&&inst[2]>3)throw std::invalid_argument("Pixel channel range.");
        if(op==4&&(inst[2]>p.inputs.size()||++samples>32))throw std::invalid_argument("Pixel sample/input limit.");
        // Ignore no payload bits: unused operands must be canonical zero.
        for(size_t k=1;k<8;++k) {
            bool used=op==0?k>=4:op==6?k<=4:op==4||op==5?k<=2:op==22?k<=3:
                ((op>=7&&op<=12)||op==21)?k<=2:op>=4?k==1:false;
            if(!used&&inst[k]!=0)throw std::invalid_argument("Noncanonical pixel operand.");
        }
        p.code.push_back(inst);
    }
    if(!doc.at("output").is_number_integer())throw std::invalid_argument("Pixel output register.");
    auto output=kn_editor::integer(doc.at("output"));if(output<0||static_cast<uint64_t>(output)>=p.code.size())throw std::invalid_argument("Pixel output range.");
    p.output=static_cast<uint32_t>(output);return p;
}
}
namespace {
using uint=uint32_t;
struct inputs {const uint8_t* images[3];uint width,height;const kn_pixel_program* p;};
float bits_float(uint bits){float value;std::memcpy(&value,&bits,4);return value;}
float sample(const inputs& s,uint slot,float u,float v,uint channel) {
    const auto* image=s.images[slot];
    float x=std::clamp(u*static_cast<float>(s.width)-.5f,0.0f,static_cast<float>(s.width-1));
    float y=std::clamp(v*static_cast<float>(s.height)-.5f,0.0f,static_cast<float>(s.height-1));
    const float nx=std::floor(x+.5f),ny=std::floor(y+.5f);
    if(std::abs(x-nx)<=.0009765625f)x=nx;
    if(std::abs(y-ny)<=.0009765625f)y=ny;
    const uint x0=static_cast<uint>(x),y0=static_cast<uint>(y),x1=std::min(x0+1,s.width-1),y1=std::min(y0+1,s.height-1);
    const float fx=x-static_cast<float>(x0),fy=y-static_cast<float>(y0);
    if(fx==0&&fy==0)return image[(y0*s.width+x0)*4+channel]/255.0f;
    const uint at[4]={(y0*s.width+x0)*4,(y0*s.width+x1)*4,(y1*s.width+x0)*4,(y1*s.width+x1)*4};
    const float weight[4]={(1-fx)*(1-fy),fx*(1-fy),(1-fx)*fy,fx*fy};float alpha=0,color=0;
    for(unsigned i=0;i<4;++i){float a=image[at[i]+3]*weight[i];alpha+=a;color+=image[at[i]+channel]*a;}
    return channel==3?alpha/255.0f:alpha==0?0:color/alpha/255.0f;
}
#define PIXEL_FN inline
#define PIXEL_PRECISE
#define PIXEL_EXTRA , const inputs& image_inputs
#define PIXEL_WORD(i,k) image_inputs.p->code[i][k]
#define PIXEL_SAMPLE(s,u,v,k) sample(image_inputs,s,u,v,k)
#define PIXEL_FLOAT(v) bits_float(v)
#define PIXEL_FLOOR(v) std::floor(v)
#define PIXEL_SQRT(v) std::sqrt(v)
#include "pixel_vm.inc"
}
int32_t KN_CALL kn_pixel_program_create(const uint8_t* text,uint32_t size,kn_pixel_program** out) noexcept {
    if(!out)return KN_INVALID_ARGUMENT;
    *out=nullptr;
    if(!text||!size||size>131072)return KN_INVALID_ARGUMENT;
    try {*out=new kn_pixel_program(kn_pixel::parse(std::string(reinterpret_cast<const char*>(text),size)));return KN_OK;}
    catch(const std::bad_alloc&){return KN_OUT_OF_MEMORY;}catch(...){return KN_INVALID_ARGUMENT;}
}
void KN_CALL kn_pixel_program_destroy(kn_pixel_program* p) noexcept {delete p;}
int32_t KN_CALL kn_pixel_program_rows(const kn_pixel_program* p,uint8_t* output,const uint8_t* source,
    const uint8_t* one,const uint8_t* two,uint32_t size,int32_t w,int32_t h,int64_t tick,int32_t first,int32_t rows) noexcept {
    if(!kn_pixel::input(p,source,one,two,size,w,h,tick,output)||first<0||rows<0||first>h||rows>h-first)return KN_INVALID_ARGUMENT;
    inputs state{{source,one,two},static_cast<uint32_t>(w),static_cast<uint32_t>(h),p};
    const float time=static_cast<float>(static_cast<double>(tick)/KN_TICKS_PER_SECOND);
    for(int y=first;y<first+rows;++y)for(int x=0;x<w;++x){const uint value=pixel_execute(static_cast<uint>(x),static_cast<uint>(y),state.width,state.height,
        static_cast<uint>(p->code.size()),p->output,time,p->seed,state);const size_t at=(static_cast<size_t>(y)*w+x)*4;std::memcpy(output+at,&value,4);}
    return KN_OK;
}
