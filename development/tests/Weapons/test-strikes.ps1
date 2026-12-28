$ErrorActionPreference = 'Stop'
$file = Join-Path $PSScriptRoot '../../../scripts/ReloaderPlugins/Plugins/Misc/Code/Strikes/StrikeController.cs'
$source = Get-Content -LiteralPath $file -Raw
$start = $source.IndexOf('internal static float KickScore')
$end = $source.IndexOf('private void Punch(', $start)
$method = $source.Substring($start, $end - $start)
$start = $source.IndexOf('private static bool OpenSide')
$end = $source.IndexOf('private void Ride(', $start)
$vehicle = $source.Substring($start, $end - $start).Replace('System.Windows.Forms.Keys.W','87')
Add-Type -ReferencedAssemblies 'System.Numerics.dll' -TypeDefinition @"
using System;
using System.Numerics;
public class SweepTest {
    $method
    $vehicle
    enum Hash { GET_IS_DOOR_VALID, IS_VEHICLE_DOOR_DAMAGED, GET_PED_IN_VEHICLE_SEAT, DISABLE_CONTROL_ACTION }
    class Function {
        public static T Call<T>(Hash h,params object[] args) {
            if(h==Hash.GET_PED_IN_VEHICLE_SEAT)return (T)(object)1;
            return (T)(object)(h==Hash.GET_IS_DOOR_VALID && (int)args[1]==1);
        }
        public static void Call(Hash h, params object[] args){}
    }
    class Ped {public int Handle=1;public Vector3 Position=-Vector3.UnitX*.45f;}
    class Model {public Tuple<Vector3,Vector3> Dimensions=Tuple.Create(-Vector3.UnitX,Vector3.UnitX);}
    class Vehicle {
        public int Handle=2;
        public Model Model=new Model();
        public Vector3 Position=Vector3.Zero,RightVector=Vector3.UnitX;
        public float Throttle=1,ThrottlePower=1;
    }
    static class Game { public static bool w; public static bool IsKeyPressed(int key){return w;} }
    bool _sawW;
    bool brake;
    bool Down(int key){return key==71 || brake;}
    void TestDrive(){
        var p=new Ped();var v=new Vehicle();
        if(!OpenSide(v,0)||OpenSide(v,1))throw new Exception("door");
        foreach(int sign in new[]{-1,1})
            if(Math.Abs(KickPoint(p,v,Vector3.UnitX*sign,true).X-sign*1.55f)>.001f)
                throw new Exception("seat offset");
        Game.w=true;ReleaseThrottle(p,v,true);
        if(v.Throttle!=1)throw new Exception("held W");
        Game.w=false;ReleaseThrottle(p,v,true);
        if(v.Throttle!=0 || v.ThrottlePower!=0)throw new Exception("stuck throttle");
        v.Throttle=1;Game.w=true;ReleaseThrottle(p,v,true);
        if(v.Throttle!=1)throw new Exception("resume");
        brake=true;Game.w=false;v.Throttle=-1;ReleaseThrottle(p,v,true);
        if(v.Throttle!=-1)throw new Exception("braking");
    }
    public static void Run() {
        new SweepTest().TestDrive();
        foreach (int side in new[]{-1,1}) {
            var outward = Vector3.UnitX * side;
            var start = outward * 1.05f;
            var end = start + Vector3.UnitY * 4;
            // First nearby actor is on the other side. Both valid targets lie between frames.
            var actors = new[]{-start, start+Vector3.UnitY*1.3f, start+Vector3.UnitY*2.7f,
                start+Vector3.UnitZ*2, end+Vector3.UnitY*2, Vector3.Zero};
            for(int i=0;i<actors.Length;i++)
                if(float.IsPositiveInfinity(KickScore(actors[i],start,end))==(i==1 || i==2))
                    throw new Exception("sweep target " + i);
            if(float.IsInfinity(KickScore(start,start,start)) || !float.IsInfinity(KickScore(-start,start,start)))
                throw new Exception("stationary kick");
            if(!float.IsInfinity(KickScore(start+outward*.8f,start,start)))
                throw new Exception("old radius");
            foreach(int order in new[]{1,-1}){
                var near=start+outward*.1f;
                var edge=start+outward*.65f;
                float best=float.PositiveInfinity;
                Vector3 winner=Vector3.Zero;
                foreach(var pos in order==1?new[]{near,edge}:new[]{edge,near}){
                    float score=KickScore(pos,start,start);
                    if(score<best){best=score;winner=pos;}
                }
                if(winner!=near)throw new Exception("nearest target");
            }
        }
    }
}
"@
[SweepTest]::Run()
'PASS: both sides, stationary, between frames, multiple targets, wrong side, height and range'
