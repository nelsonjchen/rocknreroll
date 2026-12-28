// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Text.Json;
using Godot;
using U=UnityEngine;
namespace KatamariReroll.Host.Render;

public partial class ParticleContract : Node
{
    public override void _Ready()
    {
        var scenario=RenderingServer.ScenarioCreate();
        try
        {
            int checks=0;
            void Check(bool value,string name) {checks++;if(!value) throw new Exception(name);}
            using(var material=new ShaderMaterial())
            using(var firstShader=new Shader {Code="shader_type spatial; uniform sampler2D main_texture;"})
            using(var nextShader=new Shader {Code="shader_type spatial; uniform sampler2D main_texture; uniform vec2 tile_size; uniform int alignment; uniform vec3 mesh_pivot; uniform bool mesh_mode; uniform int particle_render_mode; uniform vec4 legacy_tint; uniform vec2 uv_scale; uniform vec2 uv_offset;"})
            using(var pixels=Image.CreateEmpty(1,1,false,Image.Format.Rgba8))
            using(var texture=ImageTexture.CreateFromImage(pixels))
            using(var replacement=ImageTexture.CreateFromImage(pixels))
            {
                int shaderChanges=0;material.Changed+=()=>shaderChanges++;
                ParticleMaterialPublication publication=new();
                for(int i=0;i<1000;i++) publication.Bind(material,firstShader,texture);
                Check(shaderChanges==1,"Stable particle bindings never reassign the shader");
                publication.Bind(material,nextShader,texture);
                Check(shaderChanges==2 && material.Shader==nextShader,"Changed particle shader publishes immediately");
                publication.Bind(material,nextShader,replacement);
                using(var value=material.GetShaderParameter(ShaderUniforms.MainTexture))
                    Check(ReferenceEquals(value.AsGodotObject(),replacement),"Changed particle texture publishes without changing the shader");
                pixels.Fill(Colors.Red);replacement.Update(pixels);publication.Bind(material,nextShader,replacement);
                Check(shaderChanges==2,"Live texture pixels do not recreate the material");
                publication.TileSize(material,new Vector2(.5f,.25f));
                publication.Geometry(material,3,new Vector3(1,2,3),true,4);
                using(var value=material.GetShaderParameter(ShaderUniforms.TileSize)) Check(value.AsVector2()==new Vector2(.5f,.25f),"Particle atlas tiles publish");
                using(var value=material.GetShaderParameter(ShaderUniforms.Alignment)) Check(value.AsInt32()==3,"Particle alignment publishes");
                publication.TileSize(material,Vector2.One);publication.Geometry(material,0,Vector3.Zero,false,0);
                using(var value=material.GetShaderParameter(ShaderUniforms.MeshMode)) Check(!value.AsBool(),"Returning to sprite mode clears mesh mode");
                using(var value=material.GetShaderParameter(ShaderUniforms.ParticleRenderMode)) Check(value.AsInt32()==0,"Returning to sprite mode clears render mode");
                publication.Bind(material,nextShader,null);
                using(var value=material.GetShaderParameter(ShaderUniforms.MainTexture)) Check(value.VariantType==Variant.Type.Nil,"Removed particle texture clears the binding");
                var legacy=new U.Material(U.Shader.Find("Particles/Additive"));var legacyBlock=new U.MaterialPropertyBlock();
                publication.LegacyAdditive(material,legacy,null);
                var defaultLinear=new Color(.5f,.5f,.5f,.5f).SrgbToLinear();
                Check(material.GetShaderParameter("legacy_tint").AsVector4()==new Vector4(defaultLinear.R,defaultLinear.G,defaultLinear.B,.5f),"Legacy default Color tint linearizes RGB only");
                legacy.SetColor("_TintColor",new U.Color(1,.5f,0,.2f));legacy.mainTextureScale=new U.Vector2(2,3);
                publication.LegacyAdditive(material,legacy,null);
                var sourceLinear=new Color(1,.5f,0,.2f).SrgbToLinear();var sourceTint=new Vector4(sourceLinear.R,sourceLinear.G,sourceLinear.B,.2f);
                Check(material.GetShaderParameter("legacy_tint").AsVector4()==sourceTint && material.GetShaderParameter(ShaderUniforms.UvScale).AsVector2()==new Vector2(2,3),"Live legacy material tint and ST publish");
                legacyBlock.SetVector("_TintColor",new U.Vector4(.3f,.4f,.5f,.6f));legacyBlock.SetVector("_MainTex_ST",new U.Vector4(4,5,.2f,.3f));
                publication.LegacyAdditive(material,legacy,legacyBlock);
                Check(material.GetShaderParameter("legacy_tint").AsVector4()==new Vector4(.3f,.4f,.5f,.6f) && material.GetShaderParameter(ShaderUniforms.UvOffset).AsVector2()==new Vector2(.2f,.3f),"Legacy block retains raw vector policy and overrides ST");
                for(int i=0;i<200;i++)publication.LegacyAdditive(material,legacy,legacyBlock);
                long bytesBefore=GC.GetAllocatedBytesForCurrentThread();
                for(int i=0;i<1000;i++)publication.LegacyAdditive(material,legacy,legacyBlock);
                Check(GC.GetAllocatedBytesForCurrentThread()==bytesBefore,"Stable legacy material publication allocates no managed memory");
                legacyBlock.Clear();publication.LegacyAdditive(material,legacy,legacyBlock);
                Check(material.GetShaderParameter("legacy_tint").AsVector4()==sourceTint && material.GetShaderParameter(ShaderUniforms.UvOffset).AsVector2()==Vector2.Zero,"Clearing legacy block restores source bindings");
            }
            U.ParticleSystem Emitter()
            {
                var go=new U.GameObject("burst-contract");var ps=go.AddComponent<U.ParticleSystem>();go.AddComponent<U.ParticleSystemRenderer>();
                var main=ps.main;main.duration=2;main.loop=true;main.startLifetime=.3f;main.startSpeed=0;
                var emission=ps.emission;emission.rateOverTime=0;
                ps.source=JsonDocument.Parse("""{"EmissionModule":{"m_Bursts":[{"time":0.2,"countCurve":{"scalar":1,"minMaxState":0},"cycleCount":1,"repeatInterval":0}]}}""").RootElement.Clone();
                ps.Play(false);return ps;
            }
            void Step(ParticleBridge bridge,float dt) {U.PlayerLoop.deltaTime=dt;U.PlayerLoop.unscaledDeltaTime=dt;bridge.Flush(1);}
            var ps=Emitter();using var emitter=new ParticleBridge(ps,scenario);
            Step(emitter,.1f);Check(ps.particleCount==0,"No emission before burst time");
            Step(emitter,.15f);Check(ps.particleCount==1,"Crossing timed burst emits one particle");
            var read=new U.ParticleSystem.Particle[4];ps.GetParticles(read);
            Check(Math.Abs(read[0].remainingLifetime-.25f)<.0001f,"Birth age reflects frame crossing offset");
            Step(emitter,.3f);Check(ps.particleCount==0,"Particle expires after lifetime");
            Step(emitter,1.7f);Check(ps.particleCount==1,"Burst repeats at original system duration");
            ps.Pause(false);ps.GetParticles(read);float remaining=read[0].remainingLifetime;
            Step(emitter,1);ps.GetParticles(read);Check(Math.Abs(read[0].remainingLifetime-remaining)<.0001f,"Pause preserves particle age");
            ps.Stop(false,U.ParticleSystemStopBehavior.StopEmittingAndClear);Check(ps.particleCount==0,"Stop-and-clear removes live particles");
            ps.Emit(2);Check(ps.particleCount==2,"Explicit Emit is immediately visible through original API");
            ps.Clear(false);Step(emitter,0);Check(ps.particleCount==0,"Clear prevents emitted particles returning on flush");
            var skipped=Emitter();using var skipEmitter=new ParticleBridge(skipped,scenario);Step(skipEmitter,1);
            Check(skipped.particleCount==0,"Long frame skips births already older than lifetime");
            var timed=Emitter();var timedMain=timed.main;timedMain.loop=false;timedMain.startLifetime=2;timedMain.startDelay=.25f;
            timed.source=null;
            var timedEmission=timed.emission;timedEmission.rateOverTime=4;
            using var timedEmitter=new ParticleBridge(timed,scenario);
            Step(timedEmitter,.8f);timed.GetParticles(read);
            Check(timed.particleCount==2,"Continuous births accrue only during the active window");
            Check(Math.Abs(read[0].remainingLifetime-1.7f)<.0001f && Math.Abs(read[1].remainingLifetime-1.95f)<.0001f,
                "Continuous births retain distinct subframe ages");
            timed.Stop(false,U.ParticleSystemStopBehavior.StopEmittingAndClear);
            timedMain.startDelay=0;timedMain.startLifetime=.05f;timedMain.maxParticles=1;timedEmission.rateOverTime=10;
            timed.Play(false);Step(timedEmitter,1);
            Check(timed.particleCount==1,"Expired continuous births leave room for newer live births");
            var initialBurst=Emitter();
            initialBurst.source=JsonDocument.Parse("""{"EmissionModule":{"m_Bursts":[{"time":0,"countCurve":{"scalar":1}}]}}""").RootElement.Clone();
            using var initialBurstEmitter=new ParticleBridge(initialBurst,scenario);
            Step(initialBurstEmitter,1f/60);initialBurst.GetParticles(read);
            Check(initialBurst.particleCount==1 && read[0].remainingLifetime==read[0].startLifetime,
                "Time-zero burst starts at full life on the first update");
            initialBurst.Stop(false,U.ParticleSystemStopBehavior.StopEmittingAndClear);
            initialBurst.Play(false);Step(initialBurstEmitter,1);
            Check(initialBurst.particleCount==0,"A long first step can outlive a time-zero burst");
            var spatial=Emitter();var spatialMain=spatial.main;spatialMain.startSize=1;spatialMain.startRotation=.3f;
            spatial.source=JsonDocument.Parse("""{"InitialModule":{"size3D":true,"rotation3D":true,"startSizeY":{"scalar":2},"startSizeZ":{"scalar":3},"startRotationX":{"scalar":0.1},"startRotationY":{"scalar":0.2}}}""").RootElement.Clone();
            using var spatialEmitter=new ParticleBridge(spatial,scenario);spatial.Emit(1);spatial.GetParticles(read);
            Check(read[0].startSize3D==new U.Vector3(1,2,3),"Separate source start-size axes survive original particle API");
            Check((read[0].rotation3D-new U.Vector3(.1f,.2f,.3f)*U.Mathf.Rad2Deg).sqrMagnitude<.00001f,"Source rotation axes convert radians to particle degrees");
            var reversed=Emitter();var reversedMain=reversed.main;reversedMain.startLifetime=2;reversedMain.startRotation=.3f;
            reversed.source=JsonDocument.Parse("""{"InitialModule":{"randomizeRotationDirection":1},"RotationModule":{"enabled":true,"curve":{"scalar":1}}}""").RootElement.Clone();
            using var reversedEmitter=new ParticleBridge(reversed,scenario);reversed.Emit(1);Step(reversedEmitter,.2f);reversed.GetParticles(read);
            Check(Math.Abs(read[0].rotation+.5f*U.Mathf.Rad2Deg)<.0001f,"Flip Rotation reverses both start angle and lifetime rotation");
            var edge=ParticleBridge.SampleCone(.1f,1,20,1,0);
            Check(Math.Abs(edge.Position.x-.1f)<.0001f && Math.Abs(edge.Direction.z-MathF.Cos(20*U.Mathf.Deg2Rad))<.0001f,"Cone edge retains source radius and angle");
            var center=ParticleBridge.SampleCone(.1f,1,20,0,.4f);
            Check(center.Position.sqrMagnitude<.00001f && center.Direction==U.Vector3.forward,"Full-thickness cone includes forward center");
            var shell=ParticleBridge.SampleCone(.1f,0,20,0,.25f);
            Check(Math.Abs(shell.Position.magnitude-.1f)<.0001f,"Zero-thickness cone emits only at rim");
            var sphereInner=ParticleBridge.SampleSphere(60,.03f,0,0,0);
            var sphereOuter=ParticleBridge.SampleSphere(60,.03f,1,1,.5f);
            Check(Math.Abs(sphereInner.Position.magnitude-58.2f)<.0001f && Math.Abs(sphereOuter.Position.magnitude-60)<.0001f,"Sphere shell retains authored inner and outer radii");
            Check(sphereInner.Direction==U.Vector3.forward && sphereOuter.Direction==-U.Vector3.forward,"Sphere solid-angle endpoints reach both poles");
            var stars=Emitter();var starsMain=stars.main;starsMain.startSpeed=2;
            stars.source=JsonDocument.Parse("""{"ShapeModule":{"enabled":true,"type":0,"radiusThickness":0.03,"radius":{"value":60,"mode":0},"m_Position":{"x":3,"y":4,"z":5}}}""").RootElement.Clone();
            using var starEmitter=new ParticleBridge(stars,scenario);stars.Emit(4);stars.GetParticles(read);
            foreach(var particle in read)
            {
                var offset=particle.position-new U.Vector3(3,4,5);
                Check(offset.magnitude>=58.1999f && offset.magnitude<=60.0001f,"Sphere births use original shell and shape offset");
                Check((particle.velocity-offset.normalized*2).sqrMagnitude<.00001f,"Sphere speed follows outward source direction");
            }
            var distance=Emitter();var distanceMain=distance.main;distanceMain.startLifetime=10;distanceMain.simulationSpace=U.ParticleSystemSimulationSpace.World;
            var distanceEmission=distance.emission;distanceEmission.rateOverDistance=4;
            distance.source=JsonDocument.Parse("""{"ShapeModule":{"enabled":true,"type":0,"radius":{"value":0,"mode":0}}}""").RootElement.Clone();
            using var distanceEmitter=new ParticleBridge(distance,scenario);Step(distanceEmitter,.1f);
            distance.transform.position=new U.Vector3(.125f,0,0);Step(distanceEmitter,.1f);
            Check(distance.particleCount==0,"Distance emission retains fractional births");
            distance.transform.position=new U.Vector3(.25f,0,0);Step(distanceEmitter,.1f);
            Check(distance.particleCount==1,"Accumulated world movement emits at original per-metre rate");
            distance.transform.position=new U.Vector3(1.25f,0,0);Step(distanceEmitter,1);
            var distanceRead=new U.ParticleSystem.Particle[16];distance.GetParticles(distanceRead);
            Check(distance.particleCount==5 && Math.Abs(distanceRead[0].position.x-.25f)<.0001f,"World particles retain birth position after emitter movement");
            Check(Math.Abs(distanceRead[1].position.x-.5f)<.0001f && Math.Abs(distanceRead[4].position.x-1.25f)<.0001f,"Low-frame-rate births span travelled segment instead of clustering at endpoint");
            Check(Math.Abs(distanceRead[1].remainingLifetime-9.25f)<.0001f && Math.Abs(distanceRead[4].remainingLifetime-10)<.0001f,"Distance births retain subframe lifetime offsets");
            distance.Pause(false);distance.transform.position=new U.Vector3(10,0,0);Step(distanceEmitter,1);distance.Play(false);Step(distanceEmitter,.1f);
            Check(distance.particleCount==5,"Paused movement does not accumulate distance births");
            distanceEmission.enabled=false;distance.transform.position=new U.Vector3(20,0,0);Step(distanceEmitter,.1f);distanceEmission.enabled=true;Step(distanceEmitter,.1f);
            Check(distance.particleCount==5,"Disabled emission tracks motion without backfilling on enable");
            distance.gameObject.SetActive(false);distance.transform.position=new U.Vector3(25,0,0);Step(distanceEmitter,.1f);distance.gameObject.SetActive(true);Step(distanceEmitter,.1f);
            Check(distance.particleCount==0,"Deactivation clears, and inactive movement does not produce a reactivation trail");
            distance.Stop(false,U.ParticleSystemStopBehavior.StopEmittingAndClear);distance.transform.position=new U.Vector3(30,0,0);distance.Play(false);Step(distanceEmitter,.1f);
            Check(distance.particleCount==0,"Restart resets distance origin and fraction");
            distanceMain.loop=false;distanceMain.duration=.25f;distanceMain.startDelay=.25f;
            distance.Stop(false,U.ParticleSystemStopBehavior.StopEmittingAndClear);distance.Play(false);Step(distanceEmitter,.1f);
            distance.transform.position=new U.Vector3(32,0,0);Step(distanceEmitter,1);
            Check(distance.particleCount==2,"Only movement inside nonlooping delayed emission window produces births");
            distanceMain.simulationSpace=U.ParticleSystemSimulationSpace.Local;distanceMain.loop=true;distanceMain.startDelay=0;
            distance.Stop(false,U.ParticleSystemStopBehavior.StopEmittingAndClear);distance.Play(false);Step(distanceEmitter,.1f);
            distance.transform.position=new U.Vector3(40,0,0);Step(distanceEmitter,1);
            Check(distance.particleCount==0,"Original engine's distance emission is world-space only");
            var missingMesh=Emitter();
            missingMesh.GetComponent<U.ParticleSystemRenderer>().source=JsonDocument.Parse("""{"m_RenderMode":4,"m_RenderAlignment":3}""").RootElement.Clone();
            using var missingMeshEmitter=new ParticleBridge(missingMesh,scenario);missingMesh.Emit(1);Step(missingMeshEmitter,.1f);
            Check(missingMesh.particleCount==1,"Missing Facing geometry suppresses drawing without crashing or discarding simulation");
            var brake=Emitter();var brakeMain=brake.main;brakeMain.startLifetime=10;
            brake.source=JsonDocument.Parse("""{"RotationModule":{"enabled":true,"separateAxes":true,"x":{"minMaxState":3,"minScalar":0.87266463,"scalar":-0.87266463},"y":{"minMaxState":3,"minScalar":0.87266463,"scalar":-0.87266463},"curve":{"minMaxState":3,"minScalar":0.87266463,"scalar":-0.87266463}}}""").RootElement.Clone();
            using var brakeEmitter=new ParticleBridge(brake,scenario);brake.Emit(1);Step(brakeEmitter,.25f);brake.GetParticles(read);var quarter=read[0].rotation3D;
            Step(brakeEmitter,.75f);brake.GetParticles(read);var full=read[0].rotation3D;
            Check((full-quarter*4).sqrMagnitude<.00001f,"Brake angular rates remain stable across unequal frame durations");
            Check(Math.Abs(full.x)<=50.001f && Math.Abs(full.y)<=50.001f && Math.Abs(full.z)<=50.001f,"Reversed two-constant endpoints retain original angular-rate bounds");
            Check(Math.Abs(full.x-full.y)>.00001f && Math.Abs(full.y-full.z)>.00001f,"Separate rotation axes use independent random streams");
            brake.Pause(false);Step(brakeEmitter,1);brake.GetParticles(read);Check((read[0].rotation3D-full).sqrMagnitude<.00001f,"Paused brake particles retain orientation");
            // Birth sub-emitter: each live parent particle emits the child at
            // the child's rate over time from the parent particle's position.
            var birthChild=Emitter();var childMain=birthChild.main;childMain.startLifetime=5;
            var childEmission=birthChild.emission;childEmission.rateOverTime=10;
            birthChild.source=JsonDocument.Parse("""{"EmissionModule":{"m_Bursts":[]}}""").RootElement.Clone();
            var birthParent=Emitter();var parentMain=birthParent.main;parentMain.startLifetime=1;
            birthParent.source=JsonDocument.Parse("""{"EmissionModule":{"m_Bursts":[]},"SubModule":{"enabled":true,"subEmitters":[{"type":0,"properties":0}]}}""").RootElement.Clone();
            birthParent.m_SubEmitters=new[]{new U.ParticleSystem.SubEmitterBinding{emitter=birthChild,type=0,properties=0}};
            birthParent.transform.position=new U.Vector3(3,0,0);
            using var birthChildBridge=new ParticleBridge(birthChild,scenario);using var birthParentBridge=new ParticleBridge(birthParent,scenario);
            birthParent.Emit(2);Step(birthChildBridge,0);
            Check(birthChild.particleCount==0,"Birth child does not emit on its own");
            for(int i=0;i<5;i++){Step(birthParentBridge,.1f);Step(birthChildBridge,0);}
            Check(birthChild.particleCount==10,"Each parent particle emits its child at the child rate (2 x 10/s x 0.5 s)");
            birthChild.GetParticles(read=new U.ParticleSystem.Particle[16]);
            Check(Math.Abs(read[0].position.x-3)<.0001f,"Birth children start at the parent particle position");
            for(int i=0;i<6;i++){Step(birthParentBridge,.1f);Step(birthChildBridge,0);}
            int afterDeath=birthChild.particleCount;Step(birthParentBridge,.5f);Step(birthChildBridge,0);
            Check(birthParent.particleCount==0 && birthChild.particleCount==afterDeath,"Birth emission stops with the parent particle");
            read=new U.ParticleSystem.Particle[4];
            var ring=Emitter();var ringMain=ring.main;ringMain.startSpeed=1;
            ring.source=JsonDocument.Parse("""{"ShapeModule":{"enabled":true,"type":8,"length":0,"angle":50,"radiusThickness":0,"radius":{"value":10,"mode":0},"arc":{"value":360,"mode":0}}}""").RootElement.Clone();
            using var ringEmitter=new ParticleBridge(ring,scenario);ring.Emit(4);ring.GetParticles(read);
            foreach(var particle in read)
            {
                Check(Math.Abs(particle.position.magnitude-10)<.0001f && particle.position.z==0,"Zero-length Dash volume emits from base ring");
                Check(Math.Abs(particle.velocity.z-MathF.Cos(50*U.Mathf.Deg2Rad))<.0001f,"Dash ring direction retains original cone angle");
            }
            // The start speed is in the emitter's own units: a World effect twice as big flies twice as far (Ef_Scalestar).
            var star=Emitter();var starMain=star.main;starMain.startSpeed=4;starMain.simulationSpace=U.ParticleSystemSimulationSpace.World;
            star.source=JsonDocument.Parse("""{"ShapeModule":{"enabled":true,"type":0,"radiusThickness":1,"radius":{"value":0.5,"mode":0},"arc":{"value":360,"mode":0}}}""").RootElement.Clone();
            using var burstStarEmitter=new ParticleBridge(star,scenario);var starRead=new U.ParticleSystem.Particle[1];
            foreach(var (scaling,scale,speed) in new[]{(U.ParticleSystemScalingMode.Hierarchy,.2f,.8f),(U.ParticleSystemScalingMode.Hierarchy,1,4),(U.ParticleSystemScalingMode.Hierarchy,8,32),
                (U.ParticleSystemScalingMode.Local,8,32),(U.ParticleSystemScalingMode.Shape,8,4)})
            {
                starMain.scalingMode=scaling;star.transform.localScale=U.Vector3.one*scale;star.Clear(false);star.Emit(1);star.GetParticles(starRead);
                Check(Math.Abs(starRead[0].velocity.magnitude-speed)<speed*.0001f,$"A World emitter of {scaling} scale {scale} starts its particles at {speed} m/s, not {starRead[0].velocity.magnitude}");
            }
            var rain=Emitter();var rainMain=rain.main;rainMain.startLifetime=10;rainMain.gravityModifier=2;rainMain.startSpeed=0;
            rain.source=JsonDocument.Parse("""{"ShapeModule":{"enabled":true,"type":5,"m_Scale":{"x":4,"y":6,"z":8},"radius":{"value":1},"arc":{"value":360}},"VelocityModule":{"enabled":true,"x":{"scalar":3},"y":{"scalar":0},"z":{"scalar":0},"inWorldSpace":false}}""").RootElement.Clone();
            using var rainEmitter=new ParticleBridge(rain,scenario);rain.Emit(4);rain.GetParticles(read);
            foreach(var p in read) Check(Math.Abs(p.position.x)<=2 && Math.Abs(p.position.y)<=3 && Math.Abs(p.position.z)<=4,"Box emission respects authored volume extents");
            var initialPosition=read[0].position;Step(rainEmitter,.25f);Step(rainEmitter,.75f);rain.GetParticles(read);
            Check((read[0].position-initialPosition-new U.Vector3(3,1.625f*U.Physics.gravity.y,0)).sqrMagnitude<.0001f,
                "Gravity updates velocity before transport across unequal time steps");
            var scaledParent=new U.GameObject("scaled canvas");scaledParent.transform.localScale=U.Vector3.one*.1f;rain.transform.SetParent(scaledParent.transform,false);rain.transform.localScale=U.Vector3.one*2;
            Check(Math.Abs(rainEmitter.SimulationTransform().MultiplyVector(U.Vector3.right).magnitude-2)<.0001f,"Local particle scaling excludes parent canvas scale");
            rainMain.scalingMode=U.ParticleSystemScalingMode.Hierarchy;
            Check(Math.Abs(rainEmitter.SimulationTransform().MultiplyVector(U.Vector3.right).magnitude-.2f)<.0001f,"Hierarchy particle scaling includes parent canvas scale");
            rain.transform.localRotation=U.Quaternion.Euler(0,0,30);
            rain.transform.localScale=new U.Vector3(2,3,4);
            rainMain.startSpeed=0;
            rainMain.gravityModifier=1;
            rain.Clear(false);rain.Emit(1);
            Step(rainEmitter,.25f);rain.GetParticles(read);
            var worldVelocity=rainEmitter.SimulationTransform().MultiplyVector(read[0].velocity);
            Check((worldVelocity-U.Physics.gravity*.25f).sqrMagnitude<.00001f,
                "Scaled and rotated local simulation retains world gravity");
            var trail=Emitter();var trailMain=trail.main;trailMain.startLifetime=2;trailMain.startSpeed=2;
            trail.source=JsonDocument.Parse("""{"TrailModule":{"enabled":true,"mode":0,"textureMode":0,"ratio":1,"minVertexDistance":0.01,"lifetime":{"scalar":0.3},"widthOverTrail":{"scalar":1},"dieWithParticles":true}}""").RootElement.Clone();
            using var trailEmitter=new ParticleBridge(trail,scenario);trail.Emit(1);Step(trailEmitter,0);Step(trailEmitter,.1f);Step(trailEmitter,.1f);
            Check(trailEmitter.TrailSegments==2,"Trail retains sampled motion segments");
            Step(trailEmitter,.25f);Check(trailEmitter.TrailSegments==3,"Trail lifetime scales by owning particle lifetime");
            Step(trailEmitter,.4f);Check(trailEmitter.TrailSegments==1,"Trail expires vertices after scaled lifetime");
            trail.Clear(false);Step(trailEmitter,0);Check(trailEmitter.TrailSegments==0,"Clearing particles removes their trails");
            float fixedStep=U.Time.fixedDeltaTime;
            try
            {
                U.Time.fixedDeltaTime=.125f;
                var warm=Emitter();var warmMain=warm.main;warmMain.duration=1;warmMain.prewarm=true;warmMain.startLifetime=2;warmMain.startSpeed=1;
                var warmEmission=warm.emission;warmEmission.rateOverTime=8;warm.source=trail.source;
                using var warmEmitter=new ParticleBridge(warm,scenario);Step(warmEmitter,0);
                Check(warm.particleCount==16,"Looping prewarm covers the particles' lifetime before first frame, not one cycle");
                var warmRead=new U.ParticleSystem.Particle[16];warm.GetParticles(warmRead);
                Check(Math.Abs(warmRead[0].remainingLifetime-.125f)<.0001f && Math.Abs(warmRead[0].position.z-1.875f)<.0001f,"Prewarm integrates birth ages and movement, not only particle count");
                Check(warmEmitter.TrailSegments>0,"Prewarm retains motion samples for first-frame trails");
                Check(warm.time==0,"Prewarm preserves the Play clock phase");
                int warmSegments=warmEmitter.TrailSegments;Step(warmEmitter,0);
                Check(warm.particleCount==16 && warmEmitter.TrailSegments==warmSegments,"Prewarm runs once per playback, not once per publication");
                Step(warmEmitter,.125f);warm.GetParticles(warmRead);
                Check(warm.particleCount==16 && Math.Abs(warmRead[0].remainingLifetime-.125f)<.0001f,"Normal simulation continues from prewarmed particle ages: one dies, one is born");
                warm.Pause(false);Step(warmEmitter,1);Check(warm.particleCount==16 && warm.time==.125f,"Pause retains prewarmed state");
                warm.Stop(false,U.ParticleSystemStopBehavior.StopEmittingAndClear);Step(warmEmitter,0);
                Check(warm.particleCount==0 && warmEmitter.TrailSegments==0,"Stop-and-clear does not prewarm a stopped system");
                warm.Play(false);Step(warmEmitter,0);Check(warm.particleCount==16,"Restart prewarms a new playback cycle");
                warm.Stop(false,U.ParticleSystemStopBehavior.StopEmittingAndClear);warmMain.loop=false;warm.Play(false);Step(warmEmitter,0);
                Check(warm.particleCount==0,"Nonlooping systems ignore prewarm");
                warm.Stop(false,U.ParticleSystemStopBehavior.StopEmittingAndClear);warmMain.loop=true;warm.Play(false);warm.Pause(false);Step(warmEmitter,0);
                Check(warm.particleCount==0,"Paused first publication defers prewarm");
                warm.Play(false);Step(warmEmitter,0);Check(warm.particleCount==16,"Resuming before first simulation still prewarms");
                U.Time.fixedDeltaTime=.02f;
                // A cycle that is no part of the lifetime: the clock still ends where a cycle begins, so the burst is .5 s old.
                var phase=Emitter();var phaseMain=phase.main;phaseMain.duration=2;phaseMain.prewarm=true;phaseMain.startLifetime=1;
                phase.source=JsonDocument.Parse("""{"EmissionModule":{"m_Bursts":[{"time":1.5,"countCurve":{"scalar":1,"minMaxState":0},"cycleCount":1,"repeatInterval":0}]}}""").RootElement.Clone();
                using var phaseEmitter=new ParticleBridge(phase,scenario);Step(phaseEmitter,0);phase.GetParticles(warmRead);
                Check(phase.particleCount==1 && Math.Abs(warmRead[0].remainingLifetime-.5f)<.001f,"Prewarm ends where a cycle begins");
                // The Home Planet's stars live 1000 s, but the sky is full after five.
                var sky=Emitter();var skyMain=sky.main;skyMain.duration=1;skyMain.prewarm=true;skyMain.startLifetime=1000;skyMain.maxParticles=500;
                var skyEmission=sky.emission;skyEmission.rateOverTime=100;sky.source=null;
                var clock=System.Diagnostics.Stopwatch.StartNew();
                using var skyEmitter=new ParticleBridge(sky,scenario);Step(skyEmitter,0);
                Check(sky.particleCount==500,$"The sky is full of stars from the first frame: {sky.particleCount} of 500");
                Check(clock.ElapsedMilliseconds<500,$"Filling the sky does not hold the game up: {clock.ElapsedMilliseconds} ms");
                // The Game Over rain's back layer.
                var back=Emitter();var backMain=back.main;backMain.duration=.1f;backMain.prewarm=true;backMain.startLifetime=new U.MinMaxCurve(.3f,1);backMain.maxParticles=5000000;
                var backEmission=back.emission;backEmission.rateOverTime=2000;back.source=null;
                using var backEmitter=new ParticleBridge(back,scenario);Step(backEmitter,0);
                Check(Math.Abs(back.particleCount-1300)<80,$"The rain is as thick in the first frame as later: {back.particleCount} of about 1300");
            }
            finally {U.Time.fixedDeltaTime=fixedStep;}
            // The notice mark over a person who is seen from the side: the shader turns its quad to the camera, so half
            // of it still shows when its middle is past the edge of the picture. A draw goes by its box.
            foreach(var (mode,pivot) in new[]{(0,0f),(0,.5f),(2,0f),(3,0f)})
            {
                var mark=Emitter();var markMain=mark.main;markMain.startSize=1;mark.source=null;
                mark.transform.position=new U.Vector3(3,2,1);mark.transform.rotation=U.Quaternion.Euler(0,90,0);
                mark.GetComponent<U.ParticleSystemRenderer>().source=JsonDocument.Parse($"{{\"m_RenderMode\":{mode},\"m_Pivot\":{{\"x\":0,\"y\":{pivot.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"z\":0}}}}").RootElement.Clone();
                using var markEmitter=new ParticleBridge(mark,scenario);mark.Emit(1);Step(markEmitter,0);
                var box=((MultiMesh)typeof(ParticleBridge).GetField("mesh",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(markEmitter)).CustomAabb;
                float reach=.707f+pivot;var middle=new Vector3(3,2,-1);
                Check(box.Encloses(new Aabb(middle-Vector3.One*reach,Vector3.One*2*reach)) && box.Size.X<2*reach+.1f,$"A picture that turns to the camera has room to all sides, mode {mode}, pivot {pivot}: {box}");
            }
            // The ring round a dashing katamari and the arena's fence: both Transparent, so distance decides.
            var fence=new U.Material(U.Shader.Find("CustomBackGround")){renderQueue=3000};fence.SetFloat("_SrcBlend",5);fence.SetFloat("_DstBlend",10);fence.SetFloat("_ZWrite",0);
            int fenceOrder=MaterialBridge.Material(fence).RenderPriority,ringOrder=ParticleBridge.SubmitPriority(new U.Material(U.Shader.Find("Mobile/Particles/Additive2")),0);
            Check(fenceOrder==ringOrder,$"A dash's ring of light and see-through scenery are sorted by distance: {ringOrder} and {fenceOrder}");
            GD.Print($"PARTICLE_CONTRACT_PASS {checks}");GetTree().Quit();
        }
        catch(Exception e) {GD.PushError(e.ToString());GetTree().Quit(1);}
        finally {RenderingServer.FreeRid(scenario);}
    }
}
