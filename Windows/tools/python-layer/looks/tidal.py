"""Monochrome waves with moving gaps. Transparent RGBA."""
import numpy as np
import cv2 as cv


def render(frame, width, height, fps):
    t = frame/fps
    out = np.zeros((height*2,width*2,4),np.uint8)
    x = np.linspace(-1.1,1.1,301)
    for i,v in enumerate(np.linspace(-1,1,68)):
        z = .33*np.sin(x*3.4+t*1.8+v*1.7)+.17*np.sin(x*5.8-t*2.4+v*.7)
        y = .5+v*.29+z*np.exp(-x*x*1.6)
        pts = np.stack([(x+1)*width,y*height*2],1).round().astype('int32')
        cv.polylines(out,[pts],False,(245,244,226,255),max(1,round(height/150)),cv.LINE_AA)
    return cv.resize(out,(width,height),interpolation=cv.INTER_AREA)
