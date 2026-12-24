"""Build an editable 120 BPM event opener. Pass an audio file and a fresh output folder."""
from pathlib import Path
import argparse
from vetra_scene import Scene, key
from vetra_looks import search


def create(date):
    look = search('alloy')[0]
    ink, paper, acid = look['palette']
    scene = Scene(1280, 720, 180, 30, ink)

    def camera(f, x, y, size, angle):
        return key(f, positionX=x, positionY=y, scaleX=size, scaleY=size, rotation=angle)

    scene.python('Alloy', look['source'], (576, 576), size=[800,800], keys=[
        camera(0,520,420,2.75,-38), camera(12,630,380,1.72,-4),
        camera(15,640,360,1.02,0), camera(27,640,360,.92,7),
        camera(29,640,360,1.18,10), camera(30,1070,360,1.72,36),
        camera(40,1080,350,1.19,8), camera(56,1085,360,1.16,-3),
        camera(59,1060,390,1.32,-13), camera(60,162,330,1.9,27),
        camera(72,182,340,1.12,0), camera(86,190,355,1.05,-7),
        camera(89,354,360,1.25,-12), camera(90,640,480,2.8,8),
        camera(102,660,280,1.92,36), camera(104,695,290,1.75,40),
        camera(105,935,350,1.41,-22), camera(117,950,355,.85,0),
        camera(120,950,355,.91,2), camera(132,950,355,.87,5),
        camera(179,950,355,.82,22)])

    def title(label, content, start, end, x, y, size, dx=0, color=paper, font='Barlow Condensed Black'):
        scene.text(label,content,font,size,color,start=start,end=end,center=[x,y],
                   keys=[key(start,positionX=x+dx),key(start+6,positionX=x)] if dx else [])

    title('Opening','PULSE',15,30,640,356,282,-180,acid,'Arial Black')
    title('First line','NIGHT',30,60,332,215,254,-560)
    title('Second line','SHIFT',36,60,318,444,254,-600,acid)
    title('Date closeup',date,60,90,890,303,294,560,acid)
    title('Venue closeup','DOCK 07',66,90,881,502,92,360,paper,'Arial Black')
    title('Reprise','PULSE',90,105,640,354,285,240,acid,'Arial Black')
    title('Brand','PULSE',105,180,188,98,68,-200,acid,'Arial Black')
    title('Event first line','NIGHT',107,180,306,248,223,-480)
    title('Event second line','SHIFT',110,180,295,433,223,-500)
    title('Date',date,120,180,156,615,62,-130,acid,'Arial Black')
    title('Venue','DOCK 07',120,180,421,615,46,-130,paper,'Arial Black')
    return scene


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('audio',type=Path)
    parser.add_argument('out',type=Path)
    parser.add_argument('--date',default='09.18')
    args = parser.parse_args()
    args.out.mkdir(parents=True,exist_ok=True)
    project = args.out/'Pulse.comp'
    scene = create(args.date)
    scene.save(project)
    print(scene.export(project,args.out/'final.mp4',args.audio,shutterAngleDeg=0,crf=17))
