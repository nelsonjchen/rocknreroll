// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Godot;
namespace KatamariReroll.Host.Render;

// Native contract: use Godot's independent scalar setters as the layout oracle.
// Mirrored/skewed transforms, HDR color, signed atlas data and capacity changes
// cover representation errors that an ordinary particle screenshot can miss.
public partial class ParticleBufferContract : Node
{
    int checks,frames;string output;bool passed;
    readonly List<object> timings=new();
    void Check(bool value,string reason){checks++;if(!value)throw new InvalidOperationException(reason);}
    static MultiMesh Mesh()=>new(){TransformFormat=MultiMesh.TransformFormatEnum.Transform3D,UseColors=true,UseCustomData=true};
    public override void _Ready()
    {
        AudioServer.SetBusMute(0,true);GetWindow().Unfocusable=true;KatamariReroll.Platform.WindowService.AllowFullscreen=false;
        var args=OS.GetCmdlineUserArgs();for(int i=0;i+1<args.Length;i++)if(args[i] is "--qa-output" or "--capture-title")output=args[++i];
        if(output==null || DisplayServer.GetName()=="headless"){GetTree().Quit(1);return;}
        try
        {
            using var quad=new QuadMesh();using var scalar=Mesh();using var batched=Mesh();
            scalar.Mesh=quad;batched.Mesh=quad;
            var random=new Random(1701);
            float Next()=>(float)(random.NextDouble()*8-4);
            foreach(int count in new[]{1,2,7,64,3,0,32})
            {
                scalar.InstanceCount=count;batched.InstanceCount=count;
                var data=new float[count*ParticleInstanceBuffer.Stride];
                for(int iteration=0;iteration<5;iteration++)
                {
                    for(int i=0;i<count;i++)
                    {
                        var transform=new Transform3D(new Basis(new Vector3(Next(),Next(),Next()),new Vector3(Next(),Next(),Next()),new Vector3(Next(),Next(),Next())),new Vector3(Next()*100,Next(),Next()));
                        var color=new Color(Next(),Next(),Next(),Next());var custom=new Color(Next(),Next(),Next(),Next());
                        scalar.SetInstanceTransform(i,transform);scalar.SetInstanceColor(i,color);scalar.SetInstanceCustomData(i,custom);
                        ParticleInstanceBuffer.Write(data.AsSpan(i*ParticleInstanceBuffer.Stride,ParticleInstanceBuffer.Stride),transform,color,custom);
                    }
                    if(count>0)batched.Buffer=data;
                    int visible=count==0?0:iteration%2==0?count:count/2;
                    scalar.VisibleInstanceCount=visible;batched.VisibleInstanceCount=visible;
                    var expected=scalar.Buffer;var actual=batched.Buffer;
                    Check(expected.Length==actual.Length,$"Capacity {count}");
                    for(int i=0;i<expected.Length;i++)Check(expected[i]==actual[i],$"Native buffer {count}:{iteration}:{i}");
                    for(int i=0;i<count;i++)
                    {
                        Check(scalar.GetInstanceTransform(i)==batched.GetInstanceTransform(i),"Native transform readback");
                        Check(scalar.GetInstanceColor(i)==batched.GetInstanceColor(i),"Native color readback");
                        Check(scalar.GetInstanceCustomData(i)==batched.GetInstanceCustomData(i),"Native custom-data readback");
                    }
                    Check(batched.VisibleInstanceCount==visible,"Live instance count independent of capacity");
                }
            }
            const int iterations=256;
            foreach(var occupancy in new[]{(4,1),(4,4),(16,16),(64,16),(64,64),(256,1),(256,4),(256,16),(256,64),(256,128),(256,256),(1024,64),(1024,256),(1024,1024)})
            {
                int capacity=occupancy.Item1,particles=occupancy.Item2;
                scalar.InstanceCount=capacity;batched.InstanceCount=capacity;
                scalar.VisibleInstanceCount=particles;batched.VisibleInstanceCount=particles;
                var buffer=new float[capacity*ParticleInstanceBuffer.Stride];var pose=new Transform3D(Basis.FromEuler(new Vector3(.1f,.2f,.3f)),new Vector3(1,2,3));var tint=new Color(.25f,.5f,.75f,.8f);var atlas=new Color(.5f,.25f,-.75f,0);
                void Run(bool batch)
                {
                    for(int repeat=0;repeat<iterations;repeat++)
                    {
                        pose.Origin.X=repeat;
                        for(int i=0;i<particles;i++)
                            if(batch)ParticleInstanceBuffer.Write(buffer.AsSpan(i*ParticleInstanceBuffer.Stride,ParticleInstanceBuffer.Stride),pose,tint,atlas);
                            else{scalar.SetInstanceTransform(i,pose);scalar.SetInstanceColor(i,tint);scalar.SetInstanceCustomData(i,atlas);}
                        if(batch)batched.Buffer=buffer;
                    }
                    // Readback synchronizes queued commands on both paths.
                    Check((batch?batched:scalar).GetInstanceTransform(particles-1)==pose,"Benchmark publication completes");
                }
                Run(false);Run(true);
                for(int pair=0;pair<6;pair++)
                    for(int order=0;order<2;order++)
                    {
                        bool batch=(pair+order)%2==1;
                        long begin=Stopwatch.GetTimestamp();Run(batch);double elapsed=(Stopwatch.GetTimestamp()-begin)*1000.0/Stopwatch.Frequency;
                        timings.Add(new{pair,batch,particles,capacity,iterations,wallMs=elapsed});
                    }
            }
            passed=true;
        }
        catch(Exception error){GD.PushError(error.ToString());}
    }
    public override void _Process(double delta)
    {
        if(++frames<8)return;
        Directory.CreateDirectory(output);RenderingServer.ForceDraw();using var image=KatamariReroll.Host.Render.ViewportImage.Read(GetViewport());image.SavePng(Path.Combine(output,"title.png"));
        File.WriteAllText(Path.Combine(output,"particle-buffer.json"),JsonSerializer.Serialize(new{passed,checks,scope="Synthetic native buffer equivalence and synchronized publication throughput; not gameplay or image parity.",timings},new JsonSerializerOptions{WriteIndented=true}));
        GD.Print($"PARTICLE_BUFFER_CONTRACT {(passed?"PASS":"FAIL")} {checks}");GetTree().Quit(passed?0:1);
    }
}
