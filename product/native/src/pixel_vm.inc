// Trusted, bounded instruction evaluator shared by C++, GLSL and HLSL.
// PIXEL_WORD, PIXEL_SAMPLE, PIXEL_FLOAT, PIXEL_FLOOR, PIXEL_SQRT are adapters.
PIXEL_FN float pixel_clean(float v) {
    if(v!=v)return 0.0f;
    return v>16384.0f?16384.0f:v < -16384.0f?-16384.0f:v;
}
PIXEL_FN float pixel_sin(float v) {
    PIXEL_PRECISE float x=v-PIXEL_FLOOR(v/6.28318530718f+0.5f)*6.28318530718f;
    PIXEL_PRECISE float q=x*x;
    PIXEL_PRECISE float result=x*(1.0f+q*(-0.166666666667f+q*(0.008333333333f+q*(-0.000198412698f+q*(0.0000027557319f+q*(-0.000000025052109f+q*0.00000000016059044f))))));
    return result;
}
PIXEL_FN uint pixel_hash(uint n) {
    n^=n>>16u;n*=0x7feb352du;n^=n>>15u;n*=0x846ca68bu;n^=n>>16u;return n;
}
PIXEL_FN uint pixel_execute(uint px,uint py,uint width,uint height,uint count,uint output_register,float time,uint seed PIXEL_EXTRA) {
    PIXEL_PRECISE float r[512];
    for(uint i=0u;i<count;++i) {
        uint op=PIXEL_WORD(i,0u),a=PIXEL_WORD(i,1u),b=PIXEL_WORD(i,2u),c=PIXEL_WORD(i,3u),d=PIXEL_WORD(i,4u);
        for(uint k=0u;k<4u;++k) {
            PIXEL_PRECISE float x=0.0f,y=0.0f,v=0.0f;
            if(op>=4u)x=r[a*4u+k];
            if((op>=7u&&op<=12u)||op==21u||op==22u)y=r[b*4u+k];
            if(op==0u)v=PIXEL_FLOAT(PIXEL_WORD(i,4u+k));
            else if(op==1u)v=k==0u?(float(px)+0.5f)/float(width):k==1u?(float(py)+0.5f)/float(height):0.0f;
            else if(op==2u)v=time;
            else if(op==3u)v=k==0u?float(width):k==1u?float(height):1.0f;
            else if(op==4u)v=PIXEL_SAMPLE(b,r[a*4u],r[a*4u+1u],k);
            else if(op==5u)v=r[a*4u+b];
            else if(op==6u)v=r[(k==0u?a:k==1u?b:k==2u?c:d)*4u];
            else if(op==7u)v=x+y;
            else if(op==8u)v=x-y;
            else if(op==9u)v=x*y;
            else if(op==10u)v=(y < 0.00000001f&&y > -0.00000001f)?0.0f:x/y;
            else if(op==11u)v=x<y?x:y;
            else if(op==12u)v=x>y?x:y;
            else if(op==13u)v=pixel_sin(x);
            else if(op==14u)v=pixel_sin(x+1.57079632679f);
            else if(op==15u)v=PIXEL_FLOOR(x);
            else if(op==16u)v=x<0.0f?-x:x;
            else if(op==17u)v=PIXEL_SQRT(x>0.0f?x:0.0f);
            else if(op==18u)v=float(pixel_hash(uint(int(PIXEL_FLOOR(r[a*4u])))*0x9e3779b9u^uint(int(PIXEL_FLOOR(r[a*4u+1u])))*0x85ebca6bu^seed)&0x00ffffffu)/16777215.0f;
            else if(op==19u)v=-x;
            else if(op==20u)v=x-PIXEL_FLOOR(x);
            else if(op==21u)v=y<x?0.0f:1.0f;
            else if(op==22u)v=x>0.0f?y:r[c*4u+k];
            r[i*4u+k]=pixel_clean(v);
        }
    }
    uint packed=0u;
    for(uint k=0u;k<4u;++k) {
        float v=r[output_register*4u+k];v=v<0.0f?0.0f:v>1.0f?1.0f:v;
        packed|=uint(PIXEL_FLOOR(v*255.0f+0.5f))<<(k*8u);
    }
    return packed;
}
