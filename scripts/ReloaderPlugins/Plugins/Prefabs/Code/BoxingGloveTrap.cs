using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;
using ModPack.Core;

namespace ModPack.Prefabs
{
    public sealed partial class PrefabsPlugin
    {
        // The YDR is two metres long along its local +X axis. Place its cuff at
        // the wall surface and point +X towards the lane.
        private const string BoxingGloveModel = "prop_boxing_glove_wall";
        private const float GloveStroke = 1.35f;
        private const int GloveCycleMs = 3000;
        private const int GloveScanMs = 500;
        private const int GloveEditMs = 950;
        private readonly Dictionary<int, BoxingGloveState> _boxingGloves = new Dictionary<int, BoxingGloveState>();
        private int _boxingGloveHash;
        private int _boxingGloveNextScan;

        private sealed class BoxingGloveState
        {
            public Prop Prop;
            // Fully extended point. Menyoo's attachment offset is the REST point.
            public Vector3 Anchor;
            // Anchor and axes are parent-local while attached, world-space otherwise.
            public int Parent;
            public Vector3 X, Y, Z, Rotation;
            public Vector3 LastWorld;
            public bool Positioned;
            public bool Editing;
            public int LastEdit;
            public bool WasFrozen;
            public float PreviousExtension;
            public int Cycle;
            public readonly HashSet<int> HitVehicles = new HashSet<int>();
            public bool ImpactPlayed;
            public bool SwingPlayed;
            public readonly SwingOrder Swings = new SwingOrder();
            public readonly HashSet<int> HitPeds = new HashSet<int>();
        }

        private sealed class GlovePush
        {
            public Ped Ped;
            public Vector3 Direction;
            public int Started;
            public bool RestoreRagdoll;
            public bool Applied;
            public bool Retried;
            public int AppliedAt;
            public int Bike;
            public bool ExitRequested;
        }

        private readonly List<GlovePush> _glovePushes = new List<GlovePush>();

        private readonly Random _swingRandom=new Random();
        private sealed class SwingOrder
        {
            private readonly int[] order={1,2,3,4,5,6,7,8};
            private int cursor=8;
            public int Next(Random rng)
            {
                if(cursor==order.Length)
                {
                    int last=order[order.Length-1];
                    for(int i=order.Length-1;i>0;i--)
                    {
                        int j=rng.Next(i+1);
                        int temp=order[i]; order[i]=order[j]; order[j]=temp;
                    }
                    if(hasPrevious && order[0]==last)
                    {
                        int j=rng.Next(1,order.Length);
                        order[0]=order[j]; order[j]=last;
                    }
                    hasPrevious=true;
                    cursor=0;
                }
                return order[cursor++];
            }
            private bool hasPrevious;
        }

        #region ImpactAudio
        // Separate waveaudio devices let swings overlap the existing SoundPlayer impact.
        [System.Runtime.InteropServices.DllImport("winmm.dll",EntryPoint="mciSendStringW",
            CharSet=System.Runtime.InteropServices.CharSet.Unicode,ExactSpelling=true)]
        private static extern int GloveMci(string command, IntPtr result, int size, IntPtr callback);
        [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,ExactSpelling=true)]
        private static extern uint GetShortPathNameW(string path,System.Text.StringBuilder buffer,uint size);
        private readonly string[] _swingAliases=new string[8];
        private void LoadSwings()
        {
            string prefix="glove"+Guid.NewGuid().ToString("N").Substring(0,8);
            for(int i=0;i<8;i++)
            {
                string path=System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "ReloaderPlugins","Plugins","Prefabs","Assets","Sounds","glove_soft_"+(i+1)+".wav");
                string alias=prefix+i;
                var shortName=new System.Text.StringBuilder(512);
                uint length=GetShortPathNameW(path,shortName,512);
                if(length>0 && length<512) path=shortName.ToString();
                int error=GloveMci("open \""+path+"\" type waveaudio alias "+alias,IntPtr.Zero,0,IntPtr.Zero);
                if(error==0) _swingAliases[i]=alias;
                else PluginLog.Error("Glove swing load",new Exception(path+" MCI "+error));
            }
        }
        private void PlaySwing(int number)
        {
            string alias=_swingAliases[number-1];
            if(alias==null) return;
            int error=GloveMci("play "+alias+" from 0",IntPtr.Zero,0,IntPtr.Zero);
            if(error!=0) PluginLog.Error("Glove swing play",new Exception("MCI "+error));
        }
        private void CloseSwings()
        {
            for(int i=0;i<_swingAliases.Length;i++)
            {
                if(_swingAliases[i]!=null) GloveMci("close "+_swingAliases[i],IntPtr.Zero,0,IntPtr.Zero);
                _swingAliases[i]=null;
            }
        }
        private System.Media.SoundPlayer _gloveImpact;
        private void LoadImpactAudio()
        {
            try
            {
                string path=System.IO.Path.Combine(System.IO.Path.GetDirectoryName(
                    PluginStorage.FilePath("Weapons","Strikes.json")),"..","Sounds","STOMP_KICK_3.wav");
                _gloveImpact=new System.Media.SoundPlayer(new System.IO.MemoryStream(System.IO.File.ReadAllBytes(path),false));
                _gloveImpact.Load();
            }
            catch(Exception ex){DisposeImpactAudio(); PluginLog.Error("Glove impact load",ex);}
        }
        private void DisposeImpactAudio()
        {
            if(_gloveImpact!=null) _gloveImpact.Dispose();
            _gloveImpact=null;
        }
        private void PlayImpactAudio()
        {
            try { if(_gloveImpact!=null) _gloveImpact.Play(); }
            catch(Exception ex){PluginLog.Error("Glove impact playback",ex);}
        }
        #endregion

        private void InitializeBoxingGloves()
        {
            LoadImpactAudio();
            LoadSwings();
            _boxingGloveHash = unchecked((int)StringHash.AtStringHash(BoxingGloveModel));
            _boxingGloveNextScan = 0;
            _boxingGloves.Clear();
        }

        private static Vector3 GloveLocal(int parent, Vector3 p)
        {
            return parent == 0 ? p : Function.Call<Vector3>(Hash.GET_OFFSET_FROM_ENTITY_GIVEN_WORLD_COORDS,
                parent, p.X, p.Y, p.Z);
        }

        private static Vector3 GloveWorld(int parent, Vector3 p)
        {
            return parent == 0 ? p : Function.Call<Vector3>(Hash.GET_OFFSET_FROM_ENTITY_IN_WORLD_COORDS,
                parent, p.X, p.Y, p.Z);
        }

        // GTA rotation order 2: Rz * Rx * Ry. Use the right axis for yaw at vertical pitch.
        private static Vector3 GloveAngles(Vector3 x, Vector3 y, Vector3 z)
        {
            double h = Math.Sqrt(y.X*y.X + y.Y*y.Y);
            const double degrees = 180.0 / Math.PI;
            return new Vector3((float)(Math.Atan2(y.Z, h)*degrees),
                h < 0.0001 ? 0f : (float)(Math.Atan2(-x.Z, z.Z)*degrees),
                (float)((h < 0.0001 ? Math.Atan2(x.Y,x.X) : Math.Atan2(-y.X,y.Y))*degrees));
        }

        private static bool CaptureGlove(BoxingGloveState g, int parent, Vector3 pos, Vector3 x, Vector3 y)
        {
            if (x.LengthSquared() < .01f || y.LengthSquared() < .01f) return false;
            x.Normalize();
            Vector3 z = Vector3.Cross(x,y);
            if (z.LengthSquared() < .01f) return false;
            z.Normalize();
            g.X = x;
            g.Y = Vector3.Cross(z,x);
            g.Z = z;
            g.Rotation = GloveAngles(x,g.Y,z);
            g.Anchor = parent == 0 ? pos : pos + x*GloveStroke;
            if (!g.Positioned || parent != g.Parent)
            {
                Function.Call(Hash.FREEZE_ENTITY_POSITION, g.Prop.Handle, parent == 0);
                Function.Call(Hash.SET_ENTITY_COLLISION, g.Prop.Handle, true, true);
            }
            g.Parent = parent;
            g.Positioned = true;
            return true;
        }

        private static void PlaceGlove(BoxingGloveState g, Vector3 target)
        {
            if (g.Parent == 0)
                Function.Call(Hash.SET_ENTITY_COORDS_NO_OFFSET, g.Prop.Handle,
                    target.X, target.Y, target.Z, false, false, false);
            else
                Function.Call(Hash.ATTACH_ENTITY_TO_ENTITY, g.Prop.Handle, g.Parent, -1,
                    target.X, target.Y, target.Z, g.Rotation.X, g.Rotation.Y, g.Rotation.Z,
                    false, false, false, true, 2, true);
        }

        private void UpdateBoxingGloves()
        {
            FlushGlovePushes(false);
            if (Game.GameTime >= _boxingGloveNextScan)
            {
                _boxingGloveNextScan = Game.GameTime + GloveScanMs;
                ScanBoxingGloves();
            }
            foreach (BoxingGloveState glove in _boxingGloves.Values)
            {
                Prop prop = glove.Prop;
                if (prop == null || !prop.Exists() || prop.Model.Hash != _boxingGloveHash) continue;
                int parent = Function.Call<int>(Hash.GET_ENTITY_ATTACHED_TO, prop.Handle);
                if (parent != 0 && !Function.Call<bool>(Hash.DOES_ENTITY_EXIST, parent)) continue;
                Vector3 world = prop.Position;
                Vector3 pos = GloveLocal(parent, world);
                // Observe the actual local transform, including edits made without changing parent.
                Vector3 localX = GloveLocal(parent, world + prop.RightVector) - pos;
                Vector3 localY = GloveLocal(parent, world + prop.ForwardVector) - pos;
                bool changed = !glove.Positioned || parent != glove.Parent;
                if (changed)
                {
                    bool reparented = glove.Positioned;
                    bool samePoint = reparented && (world-glove.LastWorld).LengthSquared() < .0004f;
                    if (!CaptureGlove(glove, parent, pos, localX, localY)) continue;
                    if (samePoint) glove.Anchor = pos + glove.X*(GloveStroke-glove.PreviousExtension);
                    else if (reparented)
                    {
                        glove.Editing = true;
                        glove.LastEdit = Game.GameTime;
                        glove.PreviousExtension = parent == 0 ? GloveStroke : 0f;
                    }
                }
                else
                {
                    Vector3 expected = glove.Anchor + glove.X*(glove.PreviousExtension-GloveStroke);
                    if ((pos-expected).LengthSquared() > .000009f ||
                        (localX-glove.X).LengthSquared() > .000009f ||
                        (localY-glove.Y).LengthSquared() > .000009f)
                    {
                        if (!CaptureGlove(glove, parent, pos, localX, localY)) continue;
                        glove.Editing = true;
                        glove.LastEdit = Game.GameTime;
                        glove.PreviousExtension = parent == 0 ? GloveStroke : 0f;
                    }
                }
                int shiftedTime = Game.GameTime + (prop.Handle & 0x7fff) % GloveCycleMs;
                int cycle = shiftedTime / GloveCycleMs;
                int phase = shiftedTime % GloveCycleMs;
                if (glove.Editing)
                {
                    glove.LastWorld = world;
                    if (unchecked(Game.GameTime-glove.LastEdit) < GloveEditMs) continue;
                    // Never jump into a partly completed punch after releasing the editor.
                    if (parent != 0 && BoxingGloveExtension(phase) > 0f) continue;
                    glove.Editing = false;
                    changed = true;
                }
                if (cycle != glove.Cycle)
                {
                    glove.Cycle = cycle;
                    glove.HitVehicles.Clear();
                    glove.ImpactPlayed=false;
                    glove.SwingPlayed=false;
                    glove.HitPeds.Clear();
                }
                float extension = BoxingGloveExtension(phase);
                Vector3 target = glove.Anchor + glove.X * (extension - GloveStroke);
                if ((pos-target).LengthSquared() > .000009f) PlaceGlove(glove, target);
                glove.LastWorld = GloveWorld(parent,target);

                // Sweep only actual outward movement, including the frame reaching full extension.
                if (!changed && phase >= 1000 && phase < 1370 && extension > glove.PreviousExtension)
                {
                    if(!glove.SwingPlayed && (Game.Player.Character.Position-glove.LastWorld).LengthSquared()<=225f)
                    {
                        glove.SwingPlayed=true;
                        PlaySwing(glove.Swings.Next(_swingRandom));
                    }
                    HitPedsWithBoxingGlove(glove, glove.PreviousExtension, extension);
                }
                glove.PreviousExtension = extension;
            }
        }

        private void ScanBoxingGloves()
        {
            Ped player = Game.Player.Character;
            if (player == null || !player.Exists()) return;
            foreach (Prop prop in World.GetNearbyProps(player.Position, 130f))
            {
                if (prop == null || !prop.Exists() || prop.Model.Hash != _boxingGloveHash) continue;
                if (_boxingGloves.ContainsKey(prop.Handle)) continue;
                bool wasFrozen = prop.IsPositionFrozen;
                _boxingGloves.Add(prop.Handle, new BoxingGloveState
                {
                    Prop = prop,
                    WasFrozen = wasFrozen,
                    PreviousExtension = 0f,
                    Cycle = (Game.GameTime + (prop.Handle & 0x7fff) % GloveCycleMs) / GloveCycleMs
                });
            }
            var stale = new List<int>();
            foreach (KeyValuePair<int, BoxingGloveState> pair in _boxingGloves)
                if (pair.Value.Prop == null || !pair.Value.Prop.Exists()) stale.Add(pair.Key);
            foreach (int handle in stale) _boxingGloves.Remove(handle);
        }

        private static float BoxingGloveExtension(int phase)
        {
            if (phase < 1000 || phase >= 1900) return 0f;
            if (phase < 1220) return GloveStroke * SmoothPunch((phase - 1000) / 220f);
            if (phase < 1370) return GloveStroke;
            return GloveStroke * (1f - SmoothPunch((phase - 1370) / 530f));
        }

        private static float SmoothPunch(float value)
        {
            value = Math.Max(0f, Math.Min(1f, value));
            return value * value * (3f - 2f * value);
        }


        // Sweep all three YDR boxes relative to the knuckle centre at X=1.65.
        private static bool GloveContact(Vector3 delta, Vector3 x, Vector3 y, Vector3 z, float travel, float radius)
        {
            float a=Vector3.Dot(delta,x), b=Math.Abs(Vector3.Dot(delta,y)), c=Math.Abs(Vector3.Dot(delta,z));
            return GloveBox(a,b,c,.325f+travel*.5f,.55f,.575f,radius)
                || GloveBox(a+.55f,b,c,.625f+travel*.5f,.525f,.575f,radius)
                || GloveBox(a+1.4f,b,c,.225f+travel*.5f,.35f,.375f,radius);
        }

        private static bool GloveBox(float a,float b,float c,float width,float depth,float height,float radius)
        {
            float dx=Math.Max(0f,Math.Abs(a)-width), dy=Math.Max(0f,b-depth), dz=Math.Max(0f,c-height);
            return dx*dx + dy*dy + dz*dz <= radius*radius;
        }

        private static readonly int[] GloveBones = {11816, 24818, 31086, 63931, 36864, 14201, 52301,
            18905, 57005, 61163, 28252, 45509, 40269, 58271, 51826};

        // Approximate both wheels and frame. Sample backwards over the last frame for fast bikes.
        private static bool BikeContact(int bike, Vector3 center, Vector3 x, Vector3 y, Vector3 z, float travel)
        {
            Vector3 path = Function.Call<Vector3>(Hash.GET_ENTITY_VELOCITY,bike)
                * Math.Min(.1f,Game.LastFrameTime);
            int steps = Math.Min(32,(int)(Math.Sqrt(path.LengthSquared())/.3f)+1);
            for (int j=-1;j<=1;j++)
            {
                Vector3 p=GloveWorld(bike,new Vector3(0f,j*.75f,j==0 ? .12f : -.15f))-center;
                for(int s=0;s<=steps;s++)
                    if(GloveContact(p-path*((float)s/steps),x,y,z,travel,j==0 ? .43f : .34f)) return true;
            }
            return false;
        }

        // Sweep a row of spheres along the glove in the vehicle's own model bounds.
        private static bool VehicleContact(Vehicle v, Vector3 center, Vector3 x, float travel)
        {
            Vector3 min,max;
            v.Model.GetDimensions(out min,out max);
            Vector3 half=(max-min)*.5f;
            Vector3 start=center-x*(1.4f+travel*.5f);
            Vector3 origin=GloveLocal(v.Handle,start);
            Vector3 axis=GloveLocal(v.Handle,start+x)-origin;
            Vector3 motion=GloveLocal(v.Handle,start+v.Velocity*Math.Min(.1f,Game.LastFrameTime))-origin;
            Vector3 relative=axis*travel-motion;
            int steps=Math.Min(48,1+(int)(Math.Sqrt(relative.LengthSquared())/.25f));
            for(int i=0;i<=steps;i++)
            {
                Vector3 p=origin-(max+min)*.5f+motion+relative*((float)i/steps);
                for(int j=0;j<=5;j++)
                {
                    Vector3 q=p+axis*(j*.28f);
                    if(GloveBox(q.X,Math.Abs(q.Y),Math.Abs(q.Z),half.X,half.Y,half.Z,
                        j==0 ? .35f : j==5 ? .39f : .52f)) return true;
                }
            }
            return false;
        }

        private void HitPedsWithBoxingGlove(BoxingGloveState g, float previous, float current)
        {
            Vector3 center = GloveWorld(g.Parent, g.Anchor + g.X*(1.65f-GloveStroke+(previous+current)*.5f));
            Vector3 x = g.X, y = g.Y, z = g.Z;
            if (g.Parent != 0)
            {
                Vector3 origin = GloveWorld(g.Parent, Vector3.Zero);
                x = GloveWorld(g.Parent, x)-origin;
                y = GloveWorld(g.Parent, y)-origin;
                z = GloveWorld(g.Parent, z)-origin;
                x.Normalize(); y.Normalize(); z.Normalize();
            }
            var vehicles=World.GetNearbyVehicles(center,35f) ?? new Vehicle[0];
            var contacts=new HashSet<int>();
            foreach(Vehicle v in vehicles)
                if(v!=null && v.Exists() && v.Handle!=g.Parent && !g.HitVehicles.Contains(v.Handle)
                    && VehicleContact(v,center,x,current-previous)) contacts.Add(v.Handle);
            var candidates = new List<Ped>(World.GetNearbyPeds(center, 10f) ?? new Ped[0]);
            candidates.Add(Game.Player.Character);
            foreach (Ped ped in candidates)
            {
                if (ped == null || !ped.Exists() || ped.Handle == g.Parent || ped.IsDead
                    || g.HitPeds.Contains(ped.Handle) || (ped.Position-center).LengthSquared() > 100f) continue;
                int bike=0;
                if (ped.IsInVehicle())
                {
                    if (!Function.Call<bool>(Hash.IS_PED_ON_ANY_BIKE,ped.Handle)) continue;
                    bike=Function.Call<int>(Hash.GET_VEHICLE_PED_IS_IN,ped.Handle,false);
                    if (bike==0 || bike==g.Parent) continue;
                }
                else if ((ped.Position-center).LengthSquared()>12.25f) continue;
                bool frameHit=bike!=0 && (contacts.Contains(bike) || BikeContact(bike,center,x,y,z,current-previous));
                for (int i=-1; i<GloveBones.Length; ++i)
                {
                    Vector3 bone = i<0 ? ped.Position : Function.Call<Vector3>(Hash.GET_PED_BONE_COORDS, ped.Handle, GloveBones[i], 0f,0f,0f);
                    if (!frameHit && !GloveContact(bone-center,x,y,z,current-previous,i<2 ? .27f : .18f)) continue;
                    g.HitPeds.Add(ped.Handle);
                    if(bike!=0) contacts.Add(bike);
                    bool enable = !ped.CanRagdoll;
                    if (enable) ped.CanRagdoll = true;
                    if (bike!=0) Function.Call(Hash.KNOCK_PED_OFF_VEHICLE,ped.Handle);
                    else Function.Call(Hash.SET_PED_TO_RAGDOLL, ped.Handle, 1050, 1450, 0, false, false, false);
                    _glovePushes.Add(new GlovePush { Ped=ped, Bike=bike, Direction=x, Started=Game.GameTime, RestoreRagdoll=enable });
                    break;
                }
            }
            // Resolve riders first so a velocity change cannot invalidate the bike sweep.
            foreach(Vehicle v in vehicles)
            {
                if(v==null || !v.Exists() || !contacts.Contains(v.Handle) || !g.HitVehicles.Add(v.Handle)) continue;
                Vector3 velocity=v.Velocity;
                float delta=Math.Max(13f,7f-Vector3.Dot(velocity,x));
                v.Velocity=velocity+x*delta+new Vector3(0f,0f,3.5f);
            }
            if (!g.ImpactPlayed && (g.HitPeds.Count>0 || g.HitVehicles.Count>0))
            {
                g.ImpactPlayed=true;
                if ((Game.Player.Character.Position-center).LengthSquared()<=400f) PlayImpactAudio();
            }
        }

        private void FlushGlovePushes(bool stopping)
        {
            for (int i=_glovePushes.Count-1; i>=0; --i)
            {
                GlovePush push = _glovePushes[i];
                Ped ped = push.Ped;
                int age = unchecked(Game.GameTime-push.Started);
                if (ped != null && ped.Exists())
                {
                    if (push.Bike!=0 && !stopping && !ped.IsDead && age<1000)
                    {
                        if (ped.IsInVehicle())
                        {
                            if (Function.Call<int>(Hash.GET_VEHICLE_PED_IS_IN,ped.Handle,false)==push.Bike)
                            {
                                if (age>=100 && !push.ExitRequested)
                                {
                                    push.ExitRequested=true;
                                    Function.Call(Hash.TASK_LEAVE_VEHICLE,ped.Handle,push.Bike,4160);
                                }
                                continue;
                            }
                        }
                        else
                        {
                            push.Bike=0;
                            push.Started=Game.GameTime;
                            age=0;
                            if (!ped.IsRagdoll) Function.Call(Hash.SET_PED_TO_RAGDOLL,ped.Handle,1050,1450,0,false,false,false);
                        }
                    }
                    if (!stopping && !ped.IsDead && !ped.IsInVehicle() && age < 500)
                    {
                        if (!push.Applied && !ped.IsRagdoll && age < 160)
                        {
                            if (!push.Retried && age >= 60)
                            {
                                push.Retried = true;
                                ped.CanRagdoll = true;
                                Function.Call(Hash.SET_PED_TO_RAGDOLL,ped.Handle,1050,1450,0,false,false,false);
                            }
                            continue;
                        }
                        Vector3 kick = push.Direction * 10f + new Vector3(0f,0f,3.8f);
                        if (!push.Applied)
                        {
                            Function.Call(Hash.APPLY_FORCE_TO_ENTITY,ped.Handle,3,kick.X,kick.Y,kick.Z,
                                0f,0f,0f,0,false,true,true,false,true);
                            push.Applied = true;
                            push.AppliedAt = age;
                            continue;
                        }
                        if (push.AppliedAt >= 0)
                        {
                            if (age-push.AppliedAt < 50) continue;
                            if (Vector3.Dot(ped.Velocity,push.Direction)<1f) ped.Velocity = kick;
                            push.AppliedAt = -1;
                        }
                    }
                    if (push.RestoreRagdoll)
                    {
                        if (!stopping && age < 1600 && ped.IsRagdoll) continue;
                        ped.CanRagdoll = false;
                    }
                }
                _glovePushes.RemoveAt(i);
            }
        }

        private void StopBoxingGloves()
        {
            DisposeImpactAudio();
            CloseSwings();
            FlushGlovePushes(true);
            foreach (BoxingGloveState g in _boxingGloves.Values)
            {
                if (!g.Positioned || !g.Prop.Exists() || g.Prop.Model.Hash != _boxingGloveHash ||
                    Function.Call<int>(Hash.GET_ENTITY_ATTACHED_TO, g.Prop.Handle) != g.Parent) continue;
                PlaceGlove(g,g.Parent == 0 ? g.Anchor : g.Anchor-g.X*GloveStroke);
                Function.Call(Hash.FREEZE_ENTITY_POSITION,g.Prop.Handle,g.WasFrozen);
            }
            _boxingGloves.Clear();
        }
    }
}
