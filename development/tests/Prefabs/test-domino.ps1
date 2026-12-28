$ErrorActionPreference = 'Stop'
$file = Join-Path $PSScriptRoot '../../../scripts/ReloaderPlugins/Plugins/Prefabs/Code/PedDomino.cs'
$src = [IO.File]::ReadAllText((Resolve-Path $file).Path)
function Get-DominoSection($first,$last) {
    $a = $src.IndexOf($first)
    $b = $src.IndexOf($last,$a)
    return $src.Substring($a,$b-$a)
}
$wave = Get-DominoSection 'private static bool ReachedNext' 'private void TickDomino'
$row = Get-DominoSection 'private sealed class DominoRow' 'public bool Near'
$constants = Get-DominoSection 'private const int DominoCount' 'private readonly List<DominoRow>'
Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using Vector3 = DominoTest.Vec;
public class DominoTest {
    public struct Vec {
        public static Vec Zero = new Vec();
        public float X,Y,Z;
        public static Vec operator +(Vec a,Vec b){return new Vec{X=a.X+b.X,Y=a.Y+b.Y,Z=a.Z+b.Z};}
        public static Vec operator -(Vec a,Vec b){return a+b*(-1);}
        public static Vec operator *(Vec a,float n){return new Vec{X=a.X*n,Y=a.Y*n,Z=a.Z*n};}
    }
    class Ped {
        public bool IsInAir=false;
        public int Handle,Pushes,Death=-1;
        public bool IsPositionFrozen=true,CanRagdoll=false,IsDead=false,IsRagdoll=false;
        public Vec Position,Velocity=new Vec();
    }
    $constants
    $row
        public bool Alive(int i){return i!=missing;}
    }
    enum Hash {IS_ENTITY_TOUCHING_ENTITY,GET_PED_BONE_COORDS,CLEAR_PED_TASKS_IMMEDIATELY,
        SET_PED_TO_RAGDOLL,RESET_PED_RAGDOLL_TIMER,APPLY_FORCE_TO_ENTITY,SET_ENTITY_HEALTH}
    static int t,mode,missing;
    static DominoRow r;
    class Function {
        public static T Call<T>(Hash h,int i,params object[] args){
            if(h==Hash.IS_ENTITY_TOUCHING_ENTITY) return (T)(object)(mode==0);
            Vec v=r.Peds[i].Position;
            if((int)args[0]==0x796E && t-r.FellAt[i]<(mode==1?300:750)) v.Z=.75f;
            return (T)(object)v;
        }
        public static void Call(Hash h,int i,params object[] args){
            var p=r.Peds[i];
            if(h==Hash.SET_PED_TO_RAGDOLL && !(mode==2 && i==6)) p.IsRagdoll=true;
            if(h==Hash.APPLY_FORCE_TO_ENTITY){
                if(!p.IsDead || p.IsPositionFrozen || t<=p.Death)throw new Exception("early impulse");
                p.Pushes++;
            }
            if(h==Hash.SET_ENTITY_HEALTH && (int)args[0]==0){p.Death=t;p.IsDead=true;}
        }
    }
    $wave
    public static int Run(){
        int tests=0;
        foreach(int dt in new[]{8,16,33,50,83,125})
        for(mode=0;mode<4;mode++)
        for(int start=0;start<DominoCount;start++){
            missing=mode==3?8:-1;
            r=new DominoRow{Trigger=start,Dir=new Vec{X=1},Start=new Vec(),Models=new List<int>(),Stream=true,Loading=false,Since=0};
            for(int i=0;i<DominoCount;i++) r.Peds.Add(new Ped{Handle=i,Position=new Vec{X=i*Gap}});
            for(t=0;t<15000;t+=dt){
                UpdateWave(r,t);
                for(int i=0;i<DominoCount;i++){
                    int age=t-r.FellAt[i];
                    var p=r.Peds[i];
                    p.IsInAir=mode==1 && age<3000;
                    if(mode==2 && r.Fallen[i] && age<3200) p.Position.X+=dt*.0003f;
                }
                SettleDomino(r,t);
                for(int i=0;i<DominoCount;i++){
                    if(i!=missing && r.Fallen[i] && r.Peds[i].IsPositionFrozen &&
                       t-r.FellAt[i]<(mode==1?3450:mode==2?3200:1950)) throw new Exception("early freeze");
                    if(i!=missing && r.Fallen[i]!=r.Peds[i].IsDead) throw new Exception("recovery window");
                    if(r.Fallen[i] && i!=start && r.FellAt[i]<=r.FellAt[i-Math.Sign(i-start)]) throw new Exception("order");
                }
            }
            for(int i=0;i<DominoCount;i++){
                var p=r.Peds[i];
                if(i==missing){if(p.Death>=0)throw new Exception("missing");continue;}
                if(!r.Done[i] || !p.IsDead || !p.IsPositionFrozen || !r.Resting[i] || p.Pushes!=1 ||
                   p.Death!=r.FellAt[i]) throw new Exception("wave "+i);
            }
            tests++;
        }
        return tests;
    }
}
"@
Write-Output ("PASS: {0} domino simulations" -f [DominoTest]::Run())
