$ErrorActionPreference='Stop'
$src=Get-Content (Join-Path $PSScriptRoot '../../../scripts/ReloaderPlugins/Plugins/Prefabs/Code/BoxingGloveTrap.cs') -Raw
$src=$src.Substring($src.IndexOf('namespace ModPack.Prefabs'))
$src=$src -replace '(?s)#region ImpactAudio.*?#endregion','static int impacts; void LoadImpactAudio(){} void DisposeImpactAudio(){} void PlayImpactAudio(){impacts++;}'
$shim=@"
using System;
using System.Collections.Generic;
using Vector3 = System.Numerics.Vector3;
namespace ModPack.Prefabs {
 static class StringHash { public static int AtStringHash(string s){return 123;} }
 class Entity {
    public int Handle;
    public Vector3 Position;
    public bool Exists(){return true;}
 }
 class Model { public int Hash=123; public void GetDimensions(out Vector3 min,out Vector3 max){max=new Vector3(.45f,1,.5f);min=-max;} }
 class Vehicle : Entity {public Model Model=new Model();public Vector3 Velocity=Vector3.Zero;}
 class Prop : Entity {
    public Model Model=new Model();
    public bool IsPositionFrozen;
    public Vector3 RightVector=Vector3.UnitX, ForwardVector=Vector3.UnitY;
    public int Parent;
 }
 class Ped : Entity {
    public bool IsDead=false, CanRagdoll=false, IsRagdoll=false, Vehicle=false;
    public bool IsInVehicle(){return Vehicle;}
    public int Hits;
    public Vector3 Velocity=Vector3.Zero;
 }
 class Player { public Ped Character=new Ped{Handle=2}; }
 static class Game { public static Player Player=new Player(); public static int GameTime; public static float LastFrameTime=.05f; }
 static class World {
    public static Vehicle[] Cars=new Vehicle[0];
    public static Vehicle[] GetNearbyVehicles(Vector3 p,float r){return Cars;}
    public static Prop P=new Prop();
    public static Ped Other=new Ped{Handle=3};
    public static Prop[] GetNearbyProps(Vector3 p,float r){return new[]{P};}
    public static Ped[] GetNearbyPeds(Vector3 p,float r){return new[]{Game.Player.Character,Other};}
 }
 enum Hash { IS_PED_ON_ANY_BIKE, GET_VEHICLE_PED_IS_IN,GET_ENTITY_VELOCITY,KNOCK_PED_OFF_VEHICLE,TASK_LEAVE_VEHICLE, APPLY_FORCE_TO_ENTITY,GET_ENTITY_ATTACHED_TO,DOES_ENTITY_EXIST,SET_ENTITY_COLLISION,GET_OFFSET_FROM_ENTITY_GIVEN_WORLD_COORDS,GET_OFFSET_FROM_ENTITY_IN_WORLD_COORDS,ATTACH_ENTITY_TO_ENTITY,SET_ENTITY_COORDS_NO_OFFSET,FREEZE_ENTITY_POSITION,GET_PED_BONE_COORDS,SET_PED_TO_RAGDOLL }
 static class Function {
    public static Vector3 Origin,BikePos,BikeVelocity; public static int Knocks,Exits; public static bool Riding;
    public static bool Turn;
    public static int AttachWrites;
    public static float LastYaw;
    static Vector3 Read(object[] args,int i){return new Vector3((float)args[i],(float)args[i+1],(float)args[i+2]);}
    static Ped Actor(object[] a){return (int)a[0]==2 ? Game.Player.Character : World.Other;}
    public static Vector3 WorldPos(Vector3 v){return Origin+(Turn ? new Vector3(-v.Y,v.X,v.Z) : v);}
    public static T Call<T>(Hash h,params object[] a){
        object result;
        if(h==Hash.IS_PED_ON_ANY_BIKE)result=Riding;
        else if(h==Hash.GET_VEHICLE_PED_IS_IN)result=88;
        else if(h==Hash.GET_ENTITY_VELOCITY)result=BikeVelocity;
        else if(h==Hash.GET_OFFSET_FROM_ENTITY_IN_WORLD_COORDS && (int)a[0]==88)result=BikePos+Read(a,1);
        else if(h==Hash.GET_ENTITY_ATTACHED_TO)result=World.P.Parent;
        else if(h==Hash.DOES_ENTITY_EXIST)result=true;
        else if(h==Hash.GET_PED_BONE_COORDS)result=Actor(a).Position+((int)a[1]==31086 ? Vector3.UnitZ*.7f : Vector3.Zero);
        else if(h==Hash.GET_OFFSET_FROM_ENTITY_IN_WORLD_COORDS)result=WorldPos(Read(a,1));
        else if(h==Hash.GET_OFFSET_FROM_ENTITY_GIVEN_WORLD_COORDS){
            foreach(var car in World.Cars)if(car.Handle!=World.P.Parent && car.Handle==(int)a[0])return (T)(object)(Read(a,1)-car.Position);
            Vector3 v=Read(a,1)-Origin;
            result=Turn ? new Vector3(v.Y,-v.X,v.Z) : v;
        }else throw new Exception(h.ToString());
        return (T)result;
    }
    public static void Call(Hash h,params object[] a){
        if(h==Hash.FREEZE_ENTITY_POSITION)World.P.IsPositionFrozen=(bool)a[1];
        if(h==Hash.SET_ENTITY_COORDS_NO_OFFSET){
            if(World.P.Parent!=0)throw new Exception("world move while attached");
            World.P.Position=Read(a,1);
        }
        if(h==Hash.ATTACH_ENTITY_TO_ENTITY){
            AttachWrites++;
            LastYaw=(float)a[8];
            if((int)a[1]!=World.P.Parent)throw new Exception("wrong parent");
            World.P.Position=WorldPos(Read(a,3));
        }
        if(h==Hash.KNOCK_PED_OFF_VEHICLE){Knocks++;if(Actor(a)==World.Other)Actor(a).Vehicle=false;}
        if(h==Hash.TASK_LEAVE_VEHICLE){Exits++;Actor(a).Vehicle=false;}
        if(h==Hash.APPLY_FORCE_TO_ENTITY && Actor(a)!=World.Other)Actor(a).Velocity+=Read(a,2);
        if(h==Hash.SET_PED_TO_RAGDOLL){Actor(a).Hits++;Actor(a).IsRagdoll=true;}
    }
 }
 public sealed partial class PrefabsPlugin {
    static int swings;
    void LoadSwings(){}
    void CloseSwings(){}
    void PlaySwing(int number){swings++;}
    static void Check(bool ok,string label){if(!ok)throw new Exception(label);}
    void Tick(int time){Game.GameTime=time;UpdateBoxingGloves();}
    public static void Test(){
        var rng=new Random(42);
        var orders=new[]{new SwingOrder(),new SwingOrder()};
        var previous=new int[2];
        for(int batch=0;batch<1000;batch++){
            var masks=new int[2];
            for(int i=0;i<8;i++)for(int j=0;j<2;j++){
                int sound=orders[j].Next(rng);
                Check(sound!=previous[j],"repeat across swing batches");
                previous[j]=sound;
                masks[j]|=1<<(sound-1);
            }
            Check(masks[0]==255 && masks[1]==255,"each glove plays all eight");
        }
        var plugin=new PrefabsPlugin();plugin.InitializeBoxingGloves();
        var p=World.P;var hero=Game.Player.Character;var npc=World.Other;
        plugin.Tick(0);
        Check(p.IsPositionFrozen && Math.Abs(p.Position.X+1.35)<.001,"rest");
        p.Parent=77;plugin.Tick(600);
        Check(!p.IsPositionFrozen && Math.Abs(p.Position.X+1.35)<.001,"attach drift");
        Function.Turn=true;Function.Origin=new Vector3(10,20,5);
        p.RightVector=Vector3.UnitY;p.ForwardVector=-Vector3.UnitX;
        p.Position=Function.WorldPos(new Vector3(-1.35f,0,0));
        hero.Position=Function.WorldPos(new Vector3(1.98f,0,-1.1f));
        npc.Position=Function.WorldPos(new Vector3(1.1f,.45f,0));
        plugin.Tick(990);plugin.Tick(1260);
        Check(Vector3.Distance(p.Position,Function.Origin)<.001,"moving parent + skipped stroke");
        Check(hero.Hits==1 && npc.Hits==1,"swept head and body");
        plugin.Tick(1290);
        Check(hero.Velocity.Y>9 && hero.Velocity.Y<11 && hero.Velocity.Z>2 && hero.Hits==1,"push once");
        plugin.Tick(1350);
        Check(npc.Velocity.Y>9 && hero.Velocity.Y<11,"ignored impulse fallback and no double push");
        hero.Velocity=Vector3.Zero;
        plugin.Tick(1600);plugin.Tick(1950);
        Check(hero.Hits==1 && hero.Velocity==Vector3.Zero,"no return push");
        npc.Vehicle=true;hero.Position=Function.WorldPos(new Vector3(1.2f,1.05f,0));
        plugin.Tick(3990);plugin.Tick(4100);
        Check(hero.Hits==1 && npc.Hits==1,"miss and vehicle");
        hero.Position=npc.Position;
        plugin.Tick(4200);Check(hero.Hits==2,"new cycle");
        plugin.Tick(5000);
        p.RightVector=Vector3.UnitY;p.ForwardVector=-Vector3.UnitX;p.Parent=0;
        plugin.Tick(5100);plugin.StopBoxingGloves();
        Check(Vector3.Distance(p.Position,Function.Origin)<.001 && !p.IsPositionFrozen && !hero.CanRagdoll,"detach and restore");
        var rot=GloveAngles(Vector3.UnitY,-Vector3.UnitX,Vector3.UnitZ);
        Check(Math.Abs(rot.Z-90)<.001,"yaw");
        Check(Math.Abs(GloveAngles(Vector3.UnitX,Vector3.UnitZ,-Vector3.UnitY).X-90)<.001,"pitch");
        p.Parent=77;
        plugin.InitializeBoxingGloves();plugin.Tick(6000);
        int writes=Function.AttachWrites;
        var anchor=new Vector3(1,.01f,2);
        p.Position=Function.WorldPos(anchor);plugin.Tick(6050);
        anchor.Y+=.01f;
        p.Position=Function.WorldPos(anchor);plugin.Tick(6400);
        p.RightVector=-Vector3.UnitX;p.ForwardVector=-Vector3.UnitY;
        plugin.Tick(6950);plugin.Tick(7210);plugin.Tick(7850);
        Check(Function.AttachWrites==writes && p.Position==Function.WorldPos(anchor),"no interference while moving or turning");
        plugin.Tick(8100);
        Check(Function.AttachWrites==writes && Vector3.Distance(p.Position,Function.WorldPos(anchor))<.001,"retain edited rest offset after timeout");
        hero.Position=Function.WorldPos(anchor+Vector3.UnitY*3.2f);
        plugin.Tick(9990);plugin.Tick(10240);plugin.Tick(10290);
        Check(Math.Abs(Function.LastYaw-90)<.001 && hero.Hits==3 && hero.Velocity.X< -6 && Vector3.Distance(p.Position,Function.WorldPos(anchor+1.35f*Vector3.UnitY))<.001,"hit from edited anchor");
        plugin.Tick(10950);
        Check(Vector3.Distance(p.Position,Function.WorldPos(anchor))<.001,"return to edited point");
        anchor+=new Vector3(.25f,.6f,-.2f);
        p.Position=Function.WorldPos(anchor);plugin.Tick(12200);
        plugin.Tick(13250);
        Check(Vector3.Distance(p.Position,Function.WorldPos(anchor))<.001,"timeout during punch");
        plugin.Tick(14000);
        for(int i=0;i<5;i++){
            Function.Origin+=new Vector3(1,-2,.25f);
            p.Position=Function.WorldPos(anchor);
            plugin.Tick(15990+i*3000);plugin.Tick(16250+i*3000);
            Check(Vector3.Distance(p.Position,Function.WorldPos(anchor+1.35f*Vector3.UnitY))<.001,"full extension");
            plugin.Tick(16950+i*3000);
            Check(Vector3.Distance(p.Position,Function.WorldPos(anchor))<.001,"no drift across cycles");
        }
        plugin.Tick(31250);
        plugin.StopBoxingGloves();
        Check(Vector3.Distance(p.Position,Function.WorldPos(anchor))<.001,"reload restores edited rest position");
        plugin.InitializeBoxingGloves();plugin.Tick(32000);
        Check(Vector3.Distance(p.Position,Function.WorldPos(anchor))<.001,"reload does not shift attachment");
        hero.Position=Function.WorldPos(anchor+Vector3.UnitY*.22f);
        npc.Vehicle=false;
        npc.Position=Function.WorldPos(anchor+Vector3.UnitY*.85f);
        int hh=hero.Hits, nh=npc.Hits;
        plugin.Tick(33990);plugin.Tick(34015);
        Check(hero.Hits==hh+1 && npc.Hits==nh+1,"attached cuff and palm");
        hero.IsRagdoll=false;
        plugin.Tick(34090);
        Check(hero.IsRagdoll && hero.Hits==hh+2,"retry ragdoll");
        plugin.Tick(34200);plugin.Tick(35100);
        Function.Riding=true;
        hero.Vehicle=npc.Vehicle=true;
        hero.IsRagdoll=npc.IsRagdoll=false;
        Function.BikePos=Function.WorldPos(anchor+Vector3.UnitY*1.65f)+Vector3.UnitY*3f;
        hero.Position=npc.Position=Function.BikePos+Vector3.UnitZ*1.4f;
        hero.Velocity=npc.Velocity=Vector3.Zero;
        int before=impacts;
        int beforeSwing=swings;
        plugin.Tick(36100);
        Check(Function.Knocks==0,"near miss");
        Function.BikeVelocity=Vector3.UnitY*60f;
        var bike=new Vehicle{Handle=88,Position=Function.BikePos,Velocity=Function.BikeVelocity};
        var car=new Vehicle{Handle=90,Position=Function.WorldPos(anchor+Vector3.UnitY*1.1f),Velocity=Vector3.UnitX*25};
        var mount=new Vehicle{Handle=77,Position=car.Position};
        var miss=new Vehicle{Handle=91,Position=car.Position+Vector3.UnitZ*4};
        World.Cars=new[]{bike,car,mount,miss};
        plugin.Tick(36150);plugin.Tick(36990);
        Check(impacts==before,"silent rest");
        Check(swings==beforeSwing,"no swing at rest");
        Check(Function.Knocks==0,"silent rest");
        Check(car.Velocity.X==25 && bike.Velocity.X==0,"vehicles safe at rest");
        plugin.Tick(37050);
        Check(car.Velocity.X< -6 && bike.Velocity.X< -12 && bike.Velocity.Z>3,"empty car and occupied bike "+car.Velocity+" "+bike.Velocity);
        Check(mount.Velocity==Vector3.Zero && miss.Velocity==Vector3.Zero,"mount and miss");
        Check(Function.Knocks==2 && !npc.Vehicle && hero.Vehicle,"fast rider and passenger on outward stroke");
        plugin.Tick(37080);plugin.Tick(37160);plugin.Tick(37190);
        Check(impacts==before+1,"one sound for bike, riders and car");
        Check(swings==beforeSwing+1,"one swing per stroke");
        Check(Function.Exits==1 && !hero.Vehicle && hero.IsRagdoll && hero.Velocity.X < -6,"fallback eject and push");
        Check(npc.IsRagdoll && npc.Velocity.X < -6 && Function.Knocks==2,"passenger ejected once");
        Check(bike.Velocity.X> -14 && car.Velocity.X> -8,"single vehicle impulse per cycle");
        World.Cars=new Vehicle[0];
        plugin.Tick(38000);
        hero.Vehicle=true;
        Function.BikeVelocity=Vector3.Zero;
        hero.Position=Function.WorldPos(anchor+Vector3.UnitY*3.1f);
        hero.Position+=Vector3.UnitZ*5;
        plugin.Tick(39900);plugin.Tick(40240);
        hero.Position-=Vector3.UnitZ*5;
        plugin.Tick(40290);plugin.Tick(40400);plugin.Tick(40900);
        Check(impacts==before+1,"silent miss and return");
        Check(swings==beforeSwing+2,"miss has swing, return does not");
        Check(Function.Knocks==2,"miss, stationary tip and return");
        plugin.Tick(42990);plugin.Tick(43240);
        Check(impacts==before+2,"next hit plays again");
        Check(Function.Knocks==3,"rider hit on extension");
    }
 }
}
"@
$src=$src.Replace('x.Normalize();','x=Vector3.Normalize(x);').Replace('y.Normalize();','y=Vector3.Normalize(y);').Replace('z.Normalize();','z=Vector3.Normalize(z);')
Add-Type -TypeDefinition ($shim+$src) -ReferencedAssemblies System.Numerics.Vectors,System.Numerics,System.Collections,System.Runtime -IgnoreWarnings
[ModPack.Prefabs.PrefabsPlugin]::Test()
'Boxing glove simulation passed'
