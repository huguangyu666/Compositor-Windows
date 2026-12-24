using Xunit;

namespace Compositor.Core.Tests;

public sealed class MeshPreviewTests
{
    private static Surface Artwork()
    {
        var image=new Surface(8,8);
        for(int y=0;y<8;y++)for(int x=0;x<8;x++)
        {int p=(y*8+x)*4;image.Pixels[p]=(byte)(x*25);image.Pixels[p+1]=(byte)(y*25);image.Pixels[p+2]=80;image.Pixels[p+3]=255;}
        return image;
    }

    [Fact]
    public void VisibleAnimatedCropMatchesTheNativeFullFrameAndKeepsTheSource()
    {
        var source=Artwork();var before=source.Pixels.ToArray();var mesh=PuppetPinTests.Mesh();
        var full=MeshAnimationRenderer.Render(source,mesh,1/mesh.CycleSeconds);
        var crop=MeshAnimationRenderer.RenderViewport(source,mesh,1/mesh.CycleSeconds,4,4,new(-2,-2),new(8,8));
        for(int y=0;y<4;y++)for(int x=0;x<4;x++)
            Assert.Equal(full.Pixels.AsSpan(((y+2)*8+x+2)*4,4).ToArray(),crop.Pixels.AsSpan((y*4+x)*4,4).ToArray());
        Assert.Equal(before,source.Pixels);
    }

    [Fact]
    public void ZoomedPreviewSamplesOriginalPixelsAndBoundsItsOutput()
    {
        var source=Artwork();var mesh=PuppetPinTests.Mesh();
        var preview=MeshAnimationRenderer.RenderViewport(source,mesh,1/mesh.CycleSeconds,16,16,new(-8,-8),new(32,32));
        Assert.Equal(16*16*4,preview.Pixels.Length);
        // View pixel (8,8) is deformed document (4,4), sampling original (3,4).
        Assert.Equal(source.Pixels.AsSpan((4*8+3)*4,4).ToArray(),preview.Pixels.AsSpan((8*16+8)*4,4).ToArray());
        var outside=MeshAnimationRenderer.RenderViewport(source,mesh,1/mesh.CycleSeconds,16,16,new(1000,1000),new(32,32));
        Assert.All(outside.Pixels,value=>Assert.Equal(0,value));
    }

    [Fact]
    public void ViewportRestPosePreservesNativePixelsAndSupportsNonSquareDisplayScale()
    {
        var source=Artwork();var mesh=PuppetPinTests.Mesh();
        var full=MeshAnimationRenderer.RenderViewport(source,mesh,0,8,8,new(0,0),new(8,8));
        Assert.Equal(source.Pixels,full.Pixels);
        var scaled=MeshAnimationRenderer.RenderViewport(source,mesh,1/mesh.CycleSeconds,16,24,new(0,0),new(16,24));
        Assert.Equal(source.Pixels.AsSpan((4*8+3)*4,4).ToArray(),scaled.Pixels.AsSpan((12*16+8)*4,4).ToArray());
    }

    [Fact]
    public void ZoomedRestAndAnimatedFramesUseTheSamePixelCenters()
    {
        var source=Artwork();var mesh=PuppetPinTests.Mesh();
        var rest=MeshAnimationRenderer.RenderViewport(source,mesh,0,16,16,new(-8,-8),new(32,32));
        // Document (4,4) must keep its center when the mesh first starts moving.
        Assert.Equal(source.Pixels.AsSpan((4*8+4)*4,4).ToArray(),rest.Pixels.AsSpan((8*16+8)*4,4).ToArray());
        var unbound=MeshAnimationRenderer.RenderViewport(source,null,0,16,16,new(-8,-8),new(32,32));
        Assert.Equal(rest.Pixels,unbound.Pixels);
    }

    [Fact]
    public void PlacedMeshRetainsPixelsThatMoveBeyondTheOriginalImageRectangle()
    {
        var source=Artwork();var mesh=OverflowMesh();
        var result=MeshAnimationRenderer.RenderPlaced(source,mesh,1/mesh.CycleSeconds);
        Assert.Equal(-2,result.Left);Assert.Equal(-3,result.Top);
        Assert.Equal(10,result.Pixels.Width);Assert.Equal(11,result.Pixels.Height);
        Assert.Equal(source.Pixels.AsSpan((3*8+3)*4,4).ToArray(),result.Pixels.Pixels.AsSpan((3*10+3)*4,4).ToArray());
        Assert.Same(source,MeshAnimationRenderer.RenderPlaced(source,mesh,0).Pixels);
    }

    [Theory]
    [InlineData(false,false,0)]
    [InlineData(true,false,31)]
    [InlineData(false,true,90)]
    [InlineData(true,true,-19)]
    public void ExpandedAnimationKeepsPlacementFlipAndUnwarpedMaskCoordinates(bool flipX,bool flipY,double rotation)
    {
        var source=Artwork();var mesh=OverflowMesh();var id=Guid.NewGuid();
        var transform=new LayerTransform{Origin=new(20,18),Size=new(16,24),Rotation=rotation,FlipX=flipX,FlipY=flipY};
        var layer=new ProjectLayerRecord{Id=id,Name="Moving",IsVisible=true,ImageFile=id+".png",MaskFile=id+".mask.png",Transform=transform};
        var snapshot=new ProjectSnapshot{Manifest=new(){Width=64,Height=64,Version=20,Layers=[layer],
            Timeline=new(){DurationFrames=25,FramesPerSecond=24,Tracks=[new(){LayerId=id,InFrame=0,OutFrame=25,Mesh=mesh}]}},
            Images=new Dictionary<Guid,Surface>{{id,source}},Masks=new Dictionary<Guid,MaskSurface>{{id,new(8,8)}}};
        var evaluated=AnimationEvaluator.Evaluate(snapshot,24);var moved=evaluated.Manifest.Layers.Single();
        PointD Point(LayerTransform placement,double u,double v)=>placement.Point(new(flipX?1-u:u,flipY?1-v:v));
        var expected=Point(transform,1.5/8,.5/8);var actual=Point(moved.Transform,3.5/10,3.5/11);
        Assert.Equal(expected.X,actual.X,7);Assert.Equal(expected.Y,actual.Y,7);
        Assert.Equal(transform,moved.MaskPlacement);Assert.Equal(transform,layer.Transform);
        Assert.Equal(new SizeD(16,24),layer.Transform.Size);
    }

    private static MeshAnimationClip OverflowMesh()
    {
        var mesh=PuppetPinTests.Mesh();
        foreach(var pin in mesh.PinAnimation!.Pins)pin.Keys[1]=pin.Keys[1] with {X=pin.X-2,Y=pin.Y-3};
        return mesh;
    }
}
