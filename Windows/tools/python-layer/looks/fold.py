"""Offset folding leaves in vermilion and aubergine. Transparent RGBA."""
import math
from PIL import Image, ImageDraw


def render(frame, width, height, fps):
    t=frame/fps
    out=Image.new('RGBA',(width*3,height*3))
    d=ImageDraw.Draw(out)
    for i in range(29):
        a=(i-14)/14
        theta=math.sin(2*t-2.7*a)*1.3+.4*a
        c,s=math.cos(theta),math.sin(theta)
        x=width*(.5+.34*a)
        y=height*(.5+.11*math.sin(4*a+2*t))
        r=min(width,height)*(.32+.1*math.cos(a*3-2*t))
        def point(u,v):
            return (3*(x+r*(c*u-s*v)),3*(y+r*(s*u+c*v)))
        d.polygon([point(-.13,-1),point(.13,-1),point(.13,1),point(-.13,1)],fill='#341633')
        d.polygon([point(-.12,-1),point(.1,-1),point(.1,1),point(-.12,1)],fill='#fa4821')
    return out.resize((width,height),Image.Resampling.LANCZOS)
