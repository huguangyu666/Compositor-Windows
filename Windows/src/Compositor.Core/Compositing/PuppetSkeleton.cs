namespace Compositor.Core;

// Open-source attribution: Ryan Juckett, Analytic Two-Bone IK in 2D.
// https://www.ryanjuckett.com/analytic-two-bone-ik-in-2d/
// Altered source: native C# world-space adaptation of the existing Puppet Lab solver.
// Copyright (c) 2008-2009 Ryan Juckett
// This software is provided 'as-is', without any express or implied warranty. In no event
// will the authors be held liable for any damages arising from the use of this software.
// Permission is granted to anyone to use this software for any purpose, including commercial
// applications, and to alter it and redistribute it freely, subject to these restrictions:
// 1. The origin of this software must not be misrepresented; you must not claim that you
// wrote the original software. An acknowledgment in product documentation is appreciated.
// 2. Altered source versions must be plainly marked as such, and must not be misrepresented
// as being the original software.
// 3. This notice may not be removed or altered from any source distribution.
public static class PuppetSkeleton
{
    public static (PointD Joint, PointD Tip) Solve(PointD root, PointD target, double first, double second, int bendSide)
    {
        if (!double.IsFinite(root.X) || !double.IsFinite(root.Y) || !double.IsFinite(target.X) || !double.IsFinite(target.Y)
            || !double.IsFinite(first) || !double.IsFinite(second) || first <= 0 || second <= 0 || bendSide is not (-1 or 1))
            throw new ArgumentException("Use finite points, positive bone lengths and bend side -1 or 1.");
        double x=target.X-root.X,y=target.Y-root.Y;
        double cosine=Math.Clamp((x*x+y*y-first*first-second*second)/(2*first*second),-1,1);
        double angle2=bendSide*Math.Acos(cosine), sine=Math.Sin(angle2);
        double adjacent=first+second*cosine,opposite=second*sine;
        double angle1=Math.Atan2(y*adjacent-x*opposite,x*adjacent+y*opposite);
        var joint=new PointD(root.X+first*Math.Cos(angle1),root.Y+first*Math.Sin(angle1));
        return (joint,new(joint.X+second*Math.Cos(angle1+angle2),joint.Y+second*Math.Sin(angle1+angle2)));
    }

    public static int BendSide(PuppetPin root,PuppetPin joint,PuppetPin tip)=>
        (joint.X-root.X)*(tip.Y-joint.Y)-(joint.Y-root.Y)*(tip.X-joint.X)<0?-1:1;

    public static bool IsValid(PuppetPinAnimation animation)
    {
        if(animation.BoneChains is null||animation.BoneChains.Count>10)return false;
        var driven=new HashSet<Guid>();var roots=new HashSet<Guid>();
        foreach(var chain in animation.BoneChains)
        {
            if(chain is null||string.IsNullOrWhiteSpace(chain.Name)||chain.Name.Length>128||chain.BendSide is not (-1 or 1)
                ||chain.RootId==chain.JointId||chain.RootId==chain.TipId||chain.JointId==chain.TipId
                ||!driven.Add(chain.JointId)||!driven.Add(chain.TipId))return false;
            var root=animation.Pins.FirstOrDefault(pin=>pin.Id==chain.RootId);
            var joint=animation.Pins.FirstOrDefault(pin=>pin.Id==chain.JointId);
            var tip=animation.Pins.FirstOrDefault(pin=>pin.Id==chain.TipId);
            if(root is null||joint is null||tip is null||joint.Kind=="fixed"||joint.Keys.Count!=0
                ||Distance(root.X,root.Y,joint.X,joint.Y)<.01||Distance(joint.X,joint.Y,tip.X,tip.Y)<.01)return false;
            roots.Add(chain.RootId);
        }
        return !roots.Overlaps(driven);
    }

    internal static void Apply(PuppetPinAnimation animation,PuppetPinKey[] poses)
    {
        foreach(var chain in animation.BoneChains)
        {
            int r=animation.Pins.FindIndex(pin=>pin.Id==chain.RootId),j=animation.Pins.FindIndex(pin=>pin.Id==chain.JointId),t=animation.Pins.FindIndex(pin=>pin.Id==chain.TipId);
            var root=animation.Pins[r];var joint=animation.Pins[j];var tip=animation.Pins[t];
            if(poses[r].X==root.X&&poses[r].Y==root.Y&&poses[t].X==tip.X&&poses[t].Y==tip.Y
                &&BendSide(root,joint,tip)==chain.BendSide)continue;
            var solved=Solve(new(poses[r].X,poses[r].Y),new(poses[t].X,poses[t].Y),
                Distance(root.X,root.Y,joint.X,joint.Y),Distance(joint.X,joint.Y,tip.X,tip.Y),chain.BendSide);
            poses[j]=poses[j] with{X=solved.Joint.X,Y=solved.Joint.Y};
            poses[t]=poses[t] with{X=solved.Tip.X,Y=solved.Tip.Y};
        }
    }

    private static double Distance(double ax,double ay,double bx,double by)=>Math.Sqrt((ax-bx)*(ax-bx)+(ay-by)*(ay-by));
}
