// Bloom architecture: three.js UnrealBloomPass / LuminosityHighPassShader,
// mrdoob and three.js contributors, MIT. https://github.com/mrdoob/three.js
// Adapted to native D3D11, three float scales and premultiplied alpha.
#include "ShaderHost.hlsli"
int Mode, Masked, Axis, Padding;
float Strength, Radius, Threshold, Scale;
float4 Pose;
float4 RotationZoom;
float4 Bounds;
float4 Params0, Params1, Params2, Params3;
int Int0, Int1, Int2, Int3;
// Wave 3 paint and clock uniforms: FilmBurn's two leak colors and the animation front.
float4 ColorA, ColorB;
float Progress, Time;

uint HashU32(uint x)
{
    x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16;
    return x;
}
float4 Bilinear(Texture2D<float4> tex, float2 coord)
{
    uint w,h; tex.GetDimensions(w,h); coord=clamp(coord,0,float2(w-1,h-1));
    int2 a=int2(coord), b=min(a+1,int2(w-1,h-1)); float2 f=coord-a;
    return lerp(lerp(tex.Load(int3(a,0)),tex.Load(int3(b.x,a.y,0)),f.x),lerp(tex.Load(int3(a.x,b.y,0)),tex.Load(int3(b,0)),f.x),f.y);
}
float Linear(float c) { return c<=.04045 ? c/12.92 : pow((c+.055)/1.055,2.4); }
float Encode(float c) { c=saturate(c); return c<=.0031308 ? c*12.92 : 1.055*pow(c,1.0/2.4)-.055; }
float4 Decode(float4 c) { return c.a<=0 ? 0 : float4(Linear(c.r/c.a),Linear(c.g/c.a),Linear(c.b/c.a),1)*c.a; }
float4 ReadSafe(int2 p)
{
    uint w,h; Input0.GetDimensions(w,h); return Input0.Load(int3(clamp(p,0,int2(w-1,h-1)),0));
}
// FilmBurn's organic field: the same seeded integer lattice and smoothstep ramp as the CPU reference.
float SmoothStep(float edge0, float edge1, float x)
{
    float t=saturate((x-edge0)/max(1e-6,edge1-edge0)); return t*t*(3.0-2.0*t);
}
float Lattice01(int ix, int iy, uint seed)
{
    uint h=HashU32(uint(ix)*0x9e3779b1u ^ HashU32(uint(iy)*0x85ebca77u ^ seed));
    return float(h>>8)*(1.0/16777216.0);
}
float Noise2(float x, float y, uint seed)
{
    int ix=int(floor(x)), iy=int(floor(y));
    float fx=x-ix, fy=y-iy;
    fx=fx*fx*(3.0-2.0*fx); fy=fy*fy*(3.0-2.0*fy);
    float top=lerp(Lattice01(ix,iy,seed),Lattice01(ix+1,iy,seed),fx);
    float bottom=lerp(Lattice01(ix,iy+1,seed),Lattice01(ix+1,iy+1,seed),fx);
    return lerp(top,bottom,fy);
}
float Fbm2(float x, float y, uint seed)
{
    float sum=0.0, amplitude=0.5, total=0.0;
    [unroll] for(int octave=0;octave<3;octave++)
    {
        sum+=Noise2(x,y,seed+uint(octave)*0x9e3779b9u)*amplitude;
        total+=amplitude; amplitude*=0.5; x*=2.03; y*=1.97;
    }
    return sum/total;
}
// Premultiplied alpha is zero beyond the canvas, which is what the CPU masks assume.
float AlphaAt(Texture2D<float4> tex, int2 q, int2 size)
{
    return (q.x<0 || q.y<0 || q.x>=size.x || q.y>=size.y) ? 0.0 : tex.Load(int3(q,0)).a;
}
float4 main(float4 position:SV_Position):SV_Target
{
    float2 p=position.xy-.5;
    if(Mode==0 || Mode==1)
    {
        float4 sum=0;
        [unroll] for(int y=0;y<2;y++) [unroll] for(int x=0;x<2;x++)
        {
            float4 c=ReadSafe(int2(p)*2+int2(x,y));
            if(Mode==0) { c=Decode(c); float l=c.a>0 ? dot(c.rgb,float3(.2126,.7152,.0722))/c.a : 0; c*=smoothstep(Threshold,Threshold+.1,l); }
            sum+=c;
        }
        return sum*.25;
    }
    if(Mode==2)
    {
        const float weights[5]={.22702703,.19459459,.12162162,.05405405,.01621622};
        float4 sum=Load0(position.xy)*weights[0];
        [unroll] for(int i=1;i<5;i++)
        {
            float2 d=Axis==0 ? float2(i*Radius/8,0) : float2(0,i*Radius/8);
            sum+=(Bilinear(Input0,p+d)+Bilinear(Input0,p-d))*weights[i];
        }
        return sum;
    }
    if(Mode==20)
    {
        // InkOutline helper pass. R carries the silhouette grown by Int0 document pixels, G the inset
        // inner edge measured against the full Int1 thickness (Int2 enables it). The composite mode
        // feathers the grown silhouette with its own box kernel, so this pass only pays max/min cost.
        uint w,h; Input0.GetDimensions(w,h); int2 size=int2(w,h); int2 ip=int2(position.xy);
        float alpha=Load0(position.xy).a;
        float grown=alpha;
        for(int gy=-Int0;gy<=Int0;gy++)
        {
            int qy=ip.y+gy; if(qy<0 || qy>=size.y) continue;
            for(int gx=-Int0;gx<=Int0;gx++) grown=max(grown,AlphaAt(Input0,int2(ip.x+gx,qy),size));
        }
        float inner=0.0;
        if(Int2!=0)
        {
            // A window that reaches past the canvas counts as transparent, so a fully opaque frame
            // still prints its inset panel border.
            bool outside=ip.x-Int1<0 || ip.x+Int1>=size.x || ip.y-Int1<0 || ip.y+Int1>=size.y;
            float lowest=alpha;
            if(outside) lowest=0.0;
            else
            {
                for(int iy=-Int1;iy<=Int1;iy++)
                    for(int ix=-Int1;ix<=Int1;ix++) lowest=min(lowest,AlphaAt(Input0,int2(ip.x+ix,ip.y+iy),size));
            }
            inner=saturate(alpha-lowest);
        }
        return float4(grown,inner,0,1);
    }
    float4 original=Load0(position.xy), result=original;
    if(Strength>0)
    {
        if(Mode==3)
        {
            float4 glow=(Bilinear(Input3,(p+.5)/2-.5)*.5+Bilinear(Input4,(p+.5)/4-.5)*.3+Bilinear(Input5,(p+.5)/8-.5)*.2)*Strength;
            float a=saturate(original.a+glow.a*(1-original.a)); float3 color=Decode(original).rgb+glow.rgb;
            result=a>0 ? float4(Encode(color.r/a),Encode(color.g/a),Encode(color.b/a),1)*a : 0;
        }
        else if(Mode==4)
        {
            float4 r=Bilinear(Input0,p+Pose.xy),b=Bilinear(Input0,p-Pose.xy);
            result=float4(r.r,original.g,b.b,max(r.a,max(original.a,b.a)));
        }
        else if(Mode==5)
        {
            uint w,h; Input0.GetDimensions(w,h); float2 q=position.xy-float2(w,h)*.5-Pose.xy;
            q=float2(q.x*RotationZoom.x+q.y*RotationZoom.y,-q.x*RotationZoom.y+q.y*RotationZoom.x)/RotationZoom.z;
            result=Bilinear(Input0,q+float2(w,h)*.5-.5);
        }
        else if(Mode==6)
        {
            uint w,h; Input0.GetDimensions(w,h);
            int yi=int(p.y);
            int slices=max(2,Int1);
            int slice=clamp((yi*slices)/max(1,int(h)),0,slices-1);
            uint h0=HashU32(uint(slice)*73856093u ^ uint(Int0)*19349663u ^ asuint(Int2));
            uint h1=HashU32(h0 ^ 0x9e3779b9u);
            float trig=((h0 & 0xFFFFu)/65535.0) < (0.35 + 0.55*Params0.x) ? 1.0 : 0.0;
            float shiftX=trig*(((h1 & 0xFFFFu)/32767.5)-1.0)*Params0.y;
            float splitX=trig*Params0.z;
            float scan=(yi & 2)!=0 ? (1.0 - 0.35*Params0.w) : 1.0;
            float2 baseCoord=float2(p.x+shiftX,p.y);
            float4 red=Bilinear(Input0,baseCoord+float2(splitX,0));
            float4 green=Bilinear(Input0,baseCoord);
            float4 blue=Bilinear(Input0,baseCoord-float2(splitX,0));
            result=float4(red.r*scan,green.g*scan,blue.b*scan,max(red.a,max(green.a,blue.a)));
        }
        else if(Mode==7)
        {
            float pr=Params0.x;
            if(pr>0.0 && pr<1.0)
            {
                uint w,h; Input0.GetDimensions(w,h);
                float rx=(position.x)/float(max(1u,w))-0.5;
                float ry=(position.y)/float(max(1u,h))-0.5;
                float u=rx*Params0.y+ry*Params0.z;
                float v=-rx*Params0.z+ry*Params0.y;
                float barW=Params0.w;
                float uShifted=u+0.62;
                int idx=int(floor(uShifted/barW));
                int bars=max(1,Int0);
                if(idx>=0 && idx<bars)
                {
                    float uLocal=(uShifted-idx*barW)/barW;
                    float dirV=(idx & 1)==1 ? -v : v;
                    float stagger=bars>1 ? (float(idx)/float(bars-1))*0.25 : 0.0;
                    float enter=saturate((pr-stagger*0.5)/0.35);
                    float exitT=saturate((pr-(0.55+stagger*0.45))/0.35);
                    float v0=-0.78+exitT*1.56;
                    float v1=-0.78+enter*1.56;
                    if(dirV>=v0 && dirV<=v1)
                    {
                        float distSide=min(uLocal,1.0-uLocal)*barW;
                        float distEnd=min(dirV-v0,v1-dirV);
                        bool isBorder=distSide<Params1.y || distEnd<Params1.x;
                        float3 rgb=isBorder ? Params3.rgb : Params2.rgb;
                        if(!isBorder && Params1.z>0.01)
                        {
                            int lane=int(uLocal*24.0);
                            uint sh=HashU32(uint(idx*997+lane*37) ^ uint(Int1*131) ^ asuint(Int2));
                            if(((sh & 255u)/255.0) < Params1.z*0.28)
                            {
                                float scratchV=float((sh>>8) & 255u)/255.0*0.55;
                                if(abs(dirV)>scratchV) rgb=lerp(rgb,float3(1.0,0.95686,0.9647),saturate(Params1.z)*0.85);
                            }
                        }
                        result=float4(rgb,1.0);
                    }
                }
            }
        }
        else if(Mode==8)
        {
            float2 d=position.xy-Params0.yz;
            float dist=sqrt(dot(d,d));
            float theta=atan2(d.y,d.x);
            float tooth=0.55*sin(theta*Params1.z+Params1.w)+0.45*cos(theta*(Params1.z*2.0-1.0)-Params1.w*1.7);
            float rLim=Params0.x*Params0.w*(1.0+Params1.y*tooth);
            float cov=saturate(0.5+(rLim-dist)/max(1.0,Params1.x));
            if(Params2.w>0.5) cov=1.0-cov;
            if(cov>0.0001)
            {
                float oa=original.a;
                float outA=saturate(oa+cov*(1.0-oa));
                result=float4(original.rgb*(1.0-cov)+Params2.rgb*cov,outA);
            }
        }
        else if(Mode==9)
        {
            float2 d=position.xy-Params0.yz;
            float r2=dot(d,d);
            float rn2=r2*Params0.w;
            float halo=exp(-rn2*4.5)*Params0.x*0.9;
            float core=exp(-rn2*55.0)*Params0.x*1.6;
            float ray=0.0;
            int axes=clamp(int(Params1.w),0,3);
            if(axes>0)
            {
                float2 cs0=Params3.xy;
                ray=max(ray,exp(-abs(-d.x*cs0.y+d.y*cs0.x)/Params1.x)*exp(-pow(d.x*cs0.x+d.y*cs0.y,2)/Params1.y));
            }
            if(axes>1)
            {
                float2 cs1=Params3.zw;
                ray=max(ray,exp(-abs(-d.x*cs1.y+d.y*cs1.x)/Params1.x)*exp(-pow(d.x*cs1.x+d.y*cs1.y,2)/Params1.y));
            }
            if(axes>2)
            {
                float2 cs2=Pose.xy;
                ray=max(ray,exp(-abs(-d.x*cs2.y+d.y*cs2.x)/Params1.x)*exp(-pow(d.x*cs2.x+d.y*cs2.y,2)/Params1.y));
            }
            ray*=Params0.x*1.15;
            float3 washRgb=float3(Pose.z,Pose.w,RotationZoom.x);
            float3 add=saturate(Params2.rgb*(halo+ray)+core+washRgb);
            float oa=original.a;
            float addA=saturate(max(add.r,max(add.g,add.b)));
            float outA=saturate(oa+addA*(1.0-oa));
            if(outA>0.0001)
            {
                float3 origStraight=oa>0.0001 ? saturate(original.rgb/oa) : 0;
                float3 scr=1.0-(1.0-origStraight)*(1.0-add);
                float3 finalStraight=oa>0.0001 ? lerp(add,scr,oa/outA) : add;
                result=float4(finalStraight*outA,outA);
            }
        }
        else if(Mode==10)
        {
            uint w,h; Input0.GetDimensions(w,h);
            float vn=position.y/float(max(1u,h));
            float m=saturate((vn-Params1.y)/max(0.0001,Params1.z));
            float mask=m*m*(3.0-2.0*m);
            if(mask>0.0001)
            {
                float un=position.x/float(max(1u,w));
                float ang=vn*Params0.w+un*Params0.z-Params1.x;
                float dx=sin(ang)*Params0.x*mask;
                float dy=cos(ang*1.15)*Params0.x*Params0.y*mask;
                result=Bilinear(Input0,p-float2(dx,dy));
            }
        }
        else if(Mode==11)
        {
            uint w,h; Input0.GetDimensions(w,h);
            float edgeX=min(position.x,float(w)-position.x);
            float edgeY=min(position.y,float(h)-position.y);
            float edgeD=min(edgeX,edgeY);
            float lineD=Params0.z>0.5 ? abs((position.y-float(h)*0.5)*Params1.x-(position.x-float(w)*0.5)*Params1.y) : 1000000.0;
            bool inBorder=edgeD<=Params0.x || lineD<=Params0.w;
            bool inAccent=!inBorder && Params0.y>0.0 && (edgeD<=Params0.x+Params0.y || lineD<=Params0.w+Params0.y);
            if(inBorder) result=float4(Params2.rgb,1.0);
            else if(inAccent) result=float4(Params3.rgb,1.0);
        }
        else if(Mode==12)
        {
            uint w,h; Input0.GetDimensions(w,h);
            float strength=Params0.x;
            float cx=Params0.y, cy=Params0.z, maxR=Params0.w;
            float density=Params1.x, innerR=Params1.y, edgeSoft=Params1.z, subMode=Params1.w;
            float cosA=Params2.x, sinA=Params2.y, rad=Params2.z;
            uint stepVal=asuint(Params2.w);
            float dx=position.x-cx, dy=position.y-cy;
            float cov=0.0;
            if(subMode<0.5)
            {
                float r=sqrt(dx*dx+dy*dy);
                float rn=r/max(1.0,maxR);
                float theta=atan2(dy,dx)+rad;
                float angNorm=frac(theta/6.28318530718);
                float sectorF=angNorm*density;
                uint sec=uint(floor(sectorF));
                float localA=frac(sectorF)-0.5;
                uint h1=HashU32(sec*2654435761u+stepVal);
                uint h2=HashU32(h1^0x9e3779b9u);
                float r1=float(h1&65535u)/65535.0;
                float r2=float(h2&65535u)/65535.0;
                float startR=innerR+r1*0.32;
                if(rn>startR && r2>0.22)
                {
                    float radialT=saturate((rn-startR)/max(0.08,1.05-startR));
                    float halfW=(0.08+r2*0.34)*radialT;
                    float lineMask=1.0-smoothstep(halfW-edgeSoft,halfW+edgeSoft,abs(localA));
                    float tipMask=smoothstep(startR,startR+0.08,rn);
                    cov=lineMask*tipMask;
                }
            }
            else
            {
                float along=dx*cosA+dy*sinA;
                float perp=-dx*sinA+dy*cosA;
                float minD=float(min(w,h));
                float laneW=max(2.0,minD/density);
                float laneF=(perp+float(h))/laneW;
                uint lane=uint(int(floor(laneF)));
                float localP=frac(laneF)-0.5;
                float normPerp=abs(perp)/max(1.0,minD*0.5);
                uint h1=HashU32(lane*2246822519u+stepVal);
                uint h2=HashU32(h1^0x85ebca6bu);
                float r1=float(h1&65535u)/65535.0;
                float r2=float(h2&65535u)/65535.0;
                float corridor=innerR*0.85+r1*0.22;
                if(normPerp>corridor && r2>0.28)
                {
                    float period=max(80.0,float(w)*(0.45+r1*0.7));
                    float seg=frac((along+r2*period)/period);
                    float segEnv=sin(seg*3.14159265);
                    float halfW=(0.07+r2*0.28)*segEnv;
                    float lineMask=1.0-smoothstep(halfW-edgeSoft,halfW+edgeSoft,abs(localP));
                    float edgeMask=smoothstep(corridor,corridor+0.14,normPerp);
                    cov=lineMask*edgeMask*smoothstep(0.05,0.25,segEnv);
                }
            }
            float a=saturate(cov*strength);
            if(a>0.0001)
            {
                float inv=1.0-a;
                result=float4(Params3.rgb*a+original.rgb*inv, a+original.a*inv);
            }
        }
        else if(Mode==13)
        {
            float mixVal=Params0.x, dotSize=Params0.y, contrast=Params0.z, baseAngle=Params0.w;
            float subMode=Params1.x, aa=Params1.y;
            float oa=original.a;
            if(oa>0.0001)
            {
                float3 orig=saturate(original.rgb/oa);
                float3 ink=Params2.rgb, paper=Params3.rgb;
                float3 ht;
                if(subMode<0.5)
                {
                    float lum=saturate((dot(orig,float3(0.299,0.587,0.114))-0.5)*contrast+0.5);
                    float c=cos(baseAngle), sn=sin(baseAngle);
                    float2 rot=float2(position.x*c-position.y*sn, position.x*sn+position.y*c)/dotSize;
                    float dist=length(frac(rot)-0.5);
                    float rad=sqrt(saturate(1.0-lum))*0.72;
                    float dotCov=1.0-smoothstep(rad-aa,rad+aa,dist);
                    ht=lerp(paper,ink,dotCov);
                }
                else
                {
                    float3 cc=saturate((orig-0.5)*contrast+0.5);
                    float3 cmy=1.0-cc;
                    float kVal=min(cmy.x,min(cmy.y,cmy.z))*0.65;
                    float angles[4]={baseAngle+0.2618, baseAngle+1.3090, baseAngle, baseAngle+0.7854};
                    float covs[4]={saturate(cmy.x-kVal*0.5), saturate(cmy.y-kVal*0.5), saturate(cmy.z-kVal*0.5), kVal};
                    float dots[4];
                    [unroll] for(int i=0;i<4;i++)
                    {
                        float c=cos(angles[i]), sn=sin(angles[i]);
                        float2 rot=float2(position.x*c-position.y*sn, position.x*sn+position.y*c)/dotSize;
                        float dist=length(frac(rot)-0.5);
                        float rad=sqrt(covs[i])*0.72;
                        dots[i]=1.0-smoothstep(rad-aa,rad+aa,dist);
                    }
                    float3 sub=float3(1.0-dots[0]*0.92, 1.0-dots[1]*0.92, 1.0-dots[2]*0.92);
                    ht=saturate(paper*sub*(1.0-dots[3]*0.88));
                }
                float3 finalCol=lerp(orig,ht,mixVal);
                result=float4(finalCol*oa,oa);
            }
        }
        else if(Mode==14)
        {
            uint w,h; Input0.GetDimensions(w,h);
            float mixVal=Params0.x, scanStr=Params0.y, bleed=Params0.z, track=Params0.w;
            float curv=Params1.x, noiseStr=Params1.y, bandCenter=Params1.z;
            uint frameHash=asuint(Params1.w);
            float u=position.x/float(max(1u,w)), v=position.y/float(max(1u,h));
            float2 n=float2(u*2.0-1.0, v*2.0-1.0);
            float r2=dot(n,n);
            float2 wuv=(n*(1.0+curv*r2))*0.5+0.5;
            if(wuv.x<0.0 || wuv.x>1.0 || wuv.y<0.0 || wuv.y>1.0)
            {
                result=float4(0,0,0,1);
            }
            else
            {
                float bandDist=abs(v-bandCenter);
                float inBand=track>0.0 ? exp(-bandDist*bandDist*380.0)*track : 0.0;
                uint rowHash=HashU32(uint(p.y)*668265263u+frameHash);
                float rowJitter=(float(rowHash&65535u)/32767.5-1.0)*(1.2*mixVal+22.0*inBand);
                float scanMask=1.0-scanStr*(0.5-0.5*cos(p.y*3.14159265));
                float2 sp=float2(wuv.x*float(w)-0.5+rowJitter, wuv.y*float(h)-0.5);
                float4 cR=Bilinear(Input0,sp+float2(bleed,0));
                float4 cG=Bilinear(Input0,sp);
                float4 cB=Bilinear(Input0,sp-float2(bleed,0));
                float alpha=max(cG.a,max(cR.a,cB.a));
                float vig=1.0-saturate(r2*curv*0.85)*0.55/0.55;
                vig=1.0-min(0.55,saturate(r2*curv*0.85));
                uint pxHash=HashU32(uint(p.x)*2246822519u^rowHash);
                float grain=(float(pxHash&65535u)/32767.5-1.0)*noiseStr;
                float snow=(inBand>0.12 && (pxHash&255u)<uint(inBand*95.0)) ? (210.0/255.0)*inBand : 0.0;
                float mult=scanMask*vig;
                result=float4(saturate(float3(cR.r,cG.g,cB.b)*mult+grain+snow), saturate(alpha));
            }
        }
        else if(Mode==15)
        {
            uint w,h; Input0.GetDimensions(w,h);
            float str=Params0.x, cx=Params0.y, cy=Params0.z, maxR=Params0.w;
            float innerR=Params1.x, chroma=Params1.y;
            int samples=int(Params1.z);
            float dx=position.x-cx, dy=position.y-cy;
            float rn=sqrt(dx*dx+dy*dy)/max(1.0,maxR);
            float falloff=smoothstep(innerR,max(innerR+0.05,1.0),rn);
            float maxPull=str*0.32*falloff;
            if(maxPull>0.0001)
            {
                float4 acc=0;
                float denom=max(1.0,float(samples-1));
                for(int i=0;i<24;i++)
                {
                    if(i>=samples) break;
                    float pull=(float(i)/denom)*maxPull;
                    float4 sG=Bilinear(Input0,p-float2(dx,dy)*pull);
                    if(chroma>0.001)
                    {
                        float4 sR=Bilinear(Input0,p-float2(dx,dy)*(pull*(1.0+chroma)));
                        float4 sB=Bilinear(Input0,p-float2(dx,dy)*(pull*(1.0-chroma)));
                        acc+=float4(sR.r,sG.g,sB.b,max(sG.a,max(sR.a,sB.a)));
                    }
                    else acc+=sG;
                }
                result=acc/float(samples);
            }
        }
        else if(Mode==16)
        {
            // InkOutline (comic sticker outline grown from alpha silhouette)
            uint w,h; Input0.GetDimensions(w,h);
            float thickness=Params0.x, soft=Params0.y, outerOnly=Params0.z;
            if(thickness>=0.5)
            {
                float oa=original.a;
                float maxA=oa, minA=oa;
                int rad=int(clamp(round(thickness),1.0,20.0));
                for(int k=0;k<16;k++)
                {
                    float ang=float(k)*0.39269908;
                    float2 dir=float2(cos(ang),sin(ang));
                    float a1=Bilinear(Input0,p+dir*float(rad)).a;
                    float a2=Bilinear(Input0,p+dir*(float(rad)*0.55)).a;
                    maxA=max(maxA,max(a1,a2));
                    minA=min(minA,min(a1,a2));
                }
                float outerBand=saturate((maxA-oa)/(1.0-soft*0.5+0.001));
                float innerBand=(outerOnly<0.5) ? saturate(oa-minA) : 0.0;
                float cov=saturate(outerBand+innerBand);
                if(cov>0.0001)
                {
                    float keep=1.0-cov;
                    result=float4(Params2.rgb*cov+original.rgb*keep, cov+original.a*keep);
                }
            }
        }
        else if(Mode==17)
        {
            // FilmBurn (organic cinema light leak screened over frame)
            uint w,h; Input0.GetDimensions(w,h);
            float energy=Params0.x, progress=Params0.y, cx=Params0.z, cy=Params0.w;
            float front=Params1.x, flicker=Params1.y, timeVal=Params1.z;
            float nx=position.x/float(max(1u,w)), ny=position.y/float(max(1u,h));
            float warp=(sin(nx*11.0+timeVal*0.8)*cos(ny*9.5-timeVal*0.6))*0.18+(sin((nx+ny)*23.0+timeVal*1.4))*0.06;
            float dist=length(float2(nx-cx,ny-cy))+warp;
            float inside=1.0-smoothstep(front-0.32,front,dist);
            float rimDelta=dist-front;
            float rim=exp(-rimDelta*rimDelta/0.0055);
            float veil=exp(-dist*dist*2.1)*(0.45+0.55*progress);
            float heat=saturate((0.55*veil+0.5*inside+1.4*rim)*flicker)*energy;
            if(heat>0.0001)
            {
                float3 tint=lerp(Params2.rgb,Params3.rgb,saturate(rim*1.1+inside*0.35));
                float3 light=saturate(tint*(heat*1.1));
                float addA=saturate(max(light.r,max(light.g,light.b)));
                float oa=original.a;
                float outA=saturate(oa+addA*(1.0-oa));
                if(outA>0.0001)
                {
                    float3 origS=oa>0.0001 ? saturate(original.rgb/oa) : 0;
                    float3 scr=1.0-(1.0-origS)*(1.0-light);
                    float3 fin=oa>0.0001 ? lerp(light,scr,oa/outA) : light;
                    result=float4(fin*outA,outA);
                }
            }
        }
        else if(Mode==18)
        {
            // PixelSort (directional bright-span streak/sort approximation for real-time GPU)
            float mixVal=Params0.x, thresh=Params0.y, maxLen=Params0.z, vert=Params0.w;
            float rev=Params1.x;
            float oa=original.a;
            float lum=oa>0.0001 ? dot(original.rgb/oa,float3(0.299,0.587,0.114)) : 0.0;
            if(lum>thresh && mixVal>0.0001)
            {
                float2 dir=vert>0.5 ? float2(0, rev>0.5 ? -1 : 1) : float2(rev>0.5 ? -1 : 1, 0);
                float4 best=original;
                float bestL=lum;
                float stepSz=max(1.0,maxLen/12.0);
                for(int i=1;i<=12;i++)
                {
                    float4 s=Bilinear(Input0,p-dir*(float(i)*stepSz));
                    float sl=s.a>0.0001 ? dot(s.rgb/s.a,float3(0.299,0.587,0.114)) : 0.0;
                    if(sl>thresh && sl>bestL) { best=s; bestL=sl; }
                }
                result=lerp(original,best,mixVal);
            }
        }
        else if(Mode==19)
        {
            // SplitScreen (slanted 2-panel or 3-panel manga dividers with accent hairlines)
            uint w,h; Input0.GetDimensions(w,h);
            float halfW=Params0.x*0.5, accentW=max(1.5,Params0.x*0.18), panels=Params0.y, offsetPx=Params0.z;
            float cosA=Params1.x, sinA=Params1.y;
            float dx=position.x-float(w)*0.5, dy=position.y-float(h)*0.5;
            float proj=dx*cosA+dy*sinA;
            float dMin=1000000.0;
            if(panels<2.5)
            {
                dMin=abs(proj-offsetPx);
            }
            else
            {
                float sp=float(w)*0.22;
                dMin=min(abs(proj-(offsetPx-sp)), abs(proj-(offsetPx+sp)));
            }
            if(dMin<=halfW) result=float4(Params2.rgb,1.0);
            else if(dMin<=halfW+accentW) result=float4(Params3.rgb,1.0);
        }
        else if(Mode==21)
        {
            // ParticleSystem: premultiplied 3D particle overlay composited additive (Int0!=0) or alpha-over.
            float4 part=Input3.Load(int3(position.xy,0));
            if(Int0!=0)
            {
                float3 rgb=saturate(original.rgb+part.rgb);
                float a=max(saturate(original.a+part.a*(1.0-original.a)),max(rgb.r,max(rgb.g,rgb.b)));
                result=float4(rgb,a);
            }
            else
            {
                result=part+original*(1.0-part.a);
            }
        }
    }
    uint4 bytes=uint4(floor(saturate(result)*255+.5)); bytes.rgb=min(bytes.rgb,bytes.a);
    if(Masked!=0)
    {
        uint coverage=uint(round(Load2(position.xy).r*255));
        bytes=(bytes*coverage+uint4(round(original*255))*(255-coverage)+127)/255;
    }
    return bytes/255.0;
}
