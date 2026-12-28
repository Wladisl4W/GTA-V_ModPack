$ErrorActionPreference='Stop'
$file=Join-Path $PSScriptRoot '../../../scripts/ReloaderPlugins/Plugins/Misc/Code/Strikes/StrikeController.cs'
$src=Get-Content $file -Raw
$i=$src.IndexOf('private void Punch(')
$methods=$src.Substring($i,$src.IndexOf('private static bool ConsumeHit', $i)-$i)
Add-Type -ReferencedAssemblies 'System.Numerics.dll' -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Numerics;
public class PunchTest {
    $methods
    class Ped {
        public int Handle;
        public Vector3 Position=Vector3.Zero,ForwardVector=Vector3.UnitY;
        public bool IsRagdoll=false,IsDead=false,CanRagdoll=false;
        public bool Exists(){return true;}
        public bool IsInVehicle(){return false;}
    }
    class Vehicle:Ped{}
    class Impact{public Ped Actor;public int Start;public bool Restore;}
    Dictionary<int,Impact> _restorePunch=new Dictionary<int,Impact>();
    Dictionary<int,int> _punched=new Dictionary<int,int>();
    int _flashUntil=0,_punchUntil;
    Vector3 _flash=Vector3.Zero;
    bool _fxRequested;
    class Strength{public int SelectedItem=610;}
    Strength _strength=new Strength();
    class GameplayCamera{public static Vector3 Direction=Vector3.UnitX;}
    enum Hash{REQUEST_NAMED_PTFX_ASSET,DRAW_LIGHT_WITH_RANGE,IS_PED_PERFORMING_MELEE_ACTION,
        GET_MELEE_TARGET_FOR_PED,SET_PED_TO_RAGDOLL,GET_PED_BONE_COORDS}
    static Ped actor=new Ped{Handle=1},victim=new Ped{Handle=2};
    class World{
        public static Ped[] GetNearbyPeds(Vector3 p,float r){return new[]{actor,victim};}
        public static Vehicle[] GetNearbyVehicles(Vector3 p,float r){return new Vehicle[0];}
    }
    static bool contact,damage;
    class Function{
        public static void Call(Hash h, params object[] args){}
        public static T Call<T>(Hash h,params object[] args){
            if(h==Hash.GET_MELEE_TARGET_FOR_PED)return (T)(object)2;
            if(h==Hash.IS_PED_PERFORMING_MELEE_ACTION)return (T)(object)true;
            if(h==Hash.GET_PED_BONE_COORDS)return (T)(object)((int)args[0]==1 && !contact?Vector3.UnitX:Vector3.Zero);
            throw new Exception(h.ToString());
        }
    }
    bool Down(int key){return false;}
    bool ConsumeHit(Ped a,Ped b){return damage;}
    int pushes,fx;
    void Push(Ped p,Vector3 f){
        if(p!=victim || f.Y!=610 || pushes!=fx)throw new Exception("force");
        pushes++;
    }
    void SuperFeedback(Vector3 p,int now){if(pushes!=++fx)throw new Exception("fx before force");}
    public static void Run(){
        var t=new PunchTest();
        t.Punch(actor,1000);
        if(t.pushes!=0)throw new Exception("miss");
        contact=true;t.Punch(actor,1016);
        if(t.pushes!=1 || t.fx!=1)throw new Exception("contact delay");
        contact=false;damage=true;t.Punch(actor,1116);
        if(t.pushes!=1 || t.fx!=1)throw new Exception("duplicate");
        t.Punch(actor,1550);
        if(t.pushes!=2 || t.fx!=2)throw new Exception("damage delay");
    }
}
"@
[PunchTest]::Run()
'PASS: miss, immediate contact, delayed damage deduplication, damage-only hit, force before feedback'
