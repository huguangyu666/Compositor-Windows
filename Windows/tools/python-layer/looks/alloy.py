"""Metallic lamellae following a rotating three-dimensional knot. Transparent RGBA."""
import math
import cv2 as cv
import numpy as np


def render(frame, width, height, fps):
    t = frame / fps
    beat = t*2 % 1
    pulse = (1-beat)**4 if beat < .8 else ((beat-.8)*5)**2
    theta = t*.94 + .18*(1-(1-beat)**4-beat)
    u = np.linspace(0, 2*math.pi, 168, endpoint=False)
    r = 1.52 + .51*np.cos(3*u+t*.71)
    p = np.stack([r*np.cos(2*u), r*np.sin(2*u), .92*np.sin(3*u+t*.71)], 1)
    def turn(i, j, a):
        c,s = math.cos(a), math.sin(a)
        p[:,[i,j]] = p[:,[i,j]] @ [[c,s],[-s,c]]
    turn(1,2,theta)
    turn(0,2,.44*math.sin(t*1.5)+.45)
    turn(0,1,-.52+t*.5)
    tangent = np.roll(p,-1,0)-np.roll(p,1,0)
    def unit(v):
        return v/np.linalg.norm(v,axis=1)[:,None]
    tangent = unit(tangent)
    a = unit(np.cross(tangent,[0,0,1]))
    b = np.cross(tangent,a)
    v = np.linspace(0,math.tau,44,endpoint=False)[None,:,None]
    radius = (.42 + .10*np.sin(5*u+t*2) + .057*pulse)[:,None,None]
    edge = p[:,None]+radius*(a[:,None]*np.cos(v)+b[:,None]*np.sin(v))
    scale = 2
    image = np.zeros((height*scale,width*scale,4),np.uint8)
    def project(points):
        xy = points[:,:,:2]/(1-points[:,:,2:]*.087)
        return np.rint((xy*min(width,height)*.184+[width/2,height/2])*scale).astype('int32')
    polygons = project(edge)
    light = np.abs(tangent @ np.array([.53,-.72,.45]))
    bands = np.clip(.5+.5*np.sin(8*light+2*u+t*1.9),0,1)
    sheen = np.clip(.12+.72*bands**3+.16*light,0,1)
    palette = np.array([[10,12,22],[40,48,76],[142,169,200],[251,250,233],[171,192,235],[250,253,255]])
    rgb = np.stack([np.interp(sheen,[0,.21,.44,.62,.77,1],c) for c in palette.T],1)
    for i in np.argsort(p[:,2]):
        color = tuple(map(int,rgb[i]))+(255,)
        cv.fillConvexPoly(image,polygons[i],color,cv.LINE_AA)
        cv.polylines(image,[polygons[i]],True,(215,230,255,255),max(1,round(width/500)),cv.LINE_AA)
    return cv.resize(image,(width,height),interpolation=cv.INTER_AREA)
