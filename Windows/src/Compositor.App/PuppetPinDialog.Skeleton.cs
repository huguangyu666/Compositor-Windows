using Compositor.Core;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Compositor.App;

internal sealed partial class PuppetPinDialog
{
    private ComboBox boneRoot=null!,boneJoint=null!,boneTip=null!,boneList=null!;
    private Button skeletonDetect=null!,boneAdd=null!,boneRemove=null!,boneFlip=null!;
    private readonly List<Line> boneLines=[];
    private readonly SolidColorBrush boneBrush = new(Tokens.Info);

    private bool IsDrivenJoint(Guid id)=>animation.BoneChains.Any(chain=>chain.JointId==id);

    private void BuildSkeletonControls(StackPanel body)
    {
        var panel=new StackPanel{Spacing=8};
        Button Action(string key,Action action,StackPanel parent)
        {var button=new Button{Content=Loc.T(key)};AutomationProperties.SetName(button,Loc.T(key));button.Click+=(_,_)=>action();parent.Children.Add(button);return button;}
        skeletonDetect=Action("PB_Detect",async()=>await DetectSkeletonAsync(),panel);
        panel.Children.Add(new TextBlock{Text=Loc.T("PB_SetupHint"),TextWrapping=TextWrapping.Wrap});
        var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
        ComboBox Choice(string label)
        {var box=new ComboBox{Header=Loc.T(label),Width=170};AutomationProperties.SetName(box,Loc.T(label));row.Children.Add(box);return box;}
        boneRoot=Choice("PB_Root");boneJoint=Choice("PB_Joint");boneTip=Choice("PB_Tip");panel.Children.Add(row);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};
        boneAdd=Action("PB_Connect",()=>
        {
            if(boneRoot.SelectedIndex<0||boneJoint.SelectedIndex<0||boneTip.SelectedIndex<0)return;
            ConnectBone(animation.Pins[boneRoot.SelectedIndex].Id,animation.Pins[boneJoint.SelectedIndex].Id,animation.Pins[boneTip.SelectedIndex].Id);
        },actions);
        boneList=new ComboBox{Width=200,PlaceholderText=Loc.T("PB_Chains")};AutomationProperties.SetName(boneList,Loc.T("PB_Chains"));actions.Children.Add(boneList);
        boneRemove=Action("PB_Disconnect",()=>
        {if(!busy&&boneList.SelectedIndex>=0){Stop();animation.BoneChains.RemoveAt(boneList.SelectedIndex);RefreshSkeletonPins();Invalidate();RefreshFields();}},actions);
        boneFlip=Action("PB_Flip",()=>
        {if(!busy&&boneList.SelectedIndex>=0){Stop();animation.BoneChains[boneList.SelectedIndex].BendSide*=-1;Invalidate();}},actions);
        panel.Children.Add(actions);boneList.SelectionChanged+=(_,_)=>RefreshSkeletonControls();
        body.Children.Add(new Expander{Header=Loc.T("PB_Title"),Content=panel,HorizontalAlignment=HorizontalAlignment.Stretch,
            HorizontalContentAlignment=HorizontalAlignment.Stretch});
    }

    private void RefreshSkeletonPins()
    {
        if(boneRoot is null)return;
        string[] names=animation.Pins.Select(pin=>pin.Name).ToArray();
        foreach(var box in new[]{boneRoot,boneJoint,boneTip})
        {int selected=box.SelectedIndex;box.ItemsSource=names;box.SelectedIndex=selected>=0&&selected<names.Length?selected:-1;}
        int at=boneList.SelectedIndex;boneList.ItemsSource=animation.BoneChains.Select(chain=>chain.Name).ToArray();
        boneList.SelectedIndex=animation.BoneChains.Count>0?Math.Clamp(at,0,animation.BoneChains.Count-1):-1;
    }

    private void RefreshSkeletonControls()
    {
        if(skeletonDetect is null)return;
        skeletonDetect.IsEnabled=!busy&&mesh is null;
        boneRoot.IsEnabled=boneJoint.IsEnabled=boneTip.IsEnabled=boneAdd.IsEnabled=!busy&&animation.Pins.Count>=3;
        boneList.IsEnabled=!busy;boneRemove.IsEnabled=boneFlip.IsEnabled=!busy&&boneList.SelectedIndex>=0;
    }

    internal bool ConnectBone(Guid rootId,Guid jointId,Guid tipId)
    {
        if(busy)return false;Stop();
        var root=animation.Pins.FirstOrDefault(pin=>pin.Id==rootId);var joint=animation.Pins.FirstOrDefault(pin=>pin.Id==jointId);var tip=animation.Pins.FirstOrDefault(pin=>pin.Id==tipId);
        if(root is null||joint is null||tip is null)return false;
        string label=root.Name+" → "+tip.Name;
        var chain=new PuppetBoneChain{Name=label[..Math.Min(label.Length,128)],RootId=rootId,JointId=jointId,TipId=tipId,BendSide=PuppetSkeleton.BendSide(root,joint,tip)};
        animation.BoneChains.Add(chain);
        if(!PuppetSkeleton.IsValid(animation)){animation.BoneChains.Remove(chain);message.Text=Loc.T("PB_Invalid");return false;}
        RefreshSkeletonPins();Invalidate();RefreshFields();return true;
    }

    private void UpdateRestBends()
    {
        foreach(var chain in animation.BoneChains)
            chain.BendSide=PuppetSkeleton.BendSide(animation.Pins.Single(pin=>pin.Id==chain.RootId),animation.Pins.Single(pin=>pin.Id==chain.JointId),animation.Pins.Single(pin=>pin.Id==chain.TipId));
    }

    internal async Task DetectSkeletonAsync()
    {
        if(busy||mesh is not null||ended)return;busy=true;Stop();RefreshControls();message.Text=Loc.T("PB_Detecting");string? error=null;
        try
        {
            var candidate=await PuppetPinBackend.DetectSkeletonAsync(source,animation,lifetime.Token);
            if(ended||!current())return;
            animation=candidate;RefreshPins(animation.Pins.First().Id);Invalidate();
        }
        catch(OperationCanceledException){}
        catch(Exception ex){error=ex.Message;}
        finally{busy=false;if(!ended){RefreshFields();RefreshControls();message.Text=error??Loc.T("PB_Correct");}}
    }

    private void DrawSkeleton(Rect fit,PuppetPinKey[]? poses)
    {
        int count=animation.BoneChains.Count*2;
        while(boneLines.Count>count){markers.Children.Remove(boneLines[^1]);boneLines.RemoveAt(boneLines.Count-1);}
        while(boneLines.Count<count){var line=new Line{Stroke=boneBrush,StrokeThickness=2,Opacity=.8};boneLines.Add(line);markers.Children.Insert(0,line);}
        int index=0;
        foreach(var chain in animation.BoneChains)
        {
            var ids=new[]{chain.RootId,chain.JointId,chain.TipId};
            for(int segment=0;segment<2;segment++)
            {
                PointD Point(Guid id){int at=animation.Pins.FindIndex(pin=>pin.Id==id);var pin=animation.Pins[at];return poses is null?new(pin.X,pin.Y):new(poses[at].X,poses[at].Y);}
                var a=Point(ids[segment]);var b=Point(ids[segment+1]);var line=boneLines[index++];
                line.X1=fit.X+a.X*fit.Width/source.Width;line.Y1=fit.Y+a.Y*fit.Height/source.Height;
                line.X2=fit.X+b.X*fit.Width/source.Width;line.Y2=fit.Y+b.Y*fit.Height/source.Height;
            }
        }
    }
}
