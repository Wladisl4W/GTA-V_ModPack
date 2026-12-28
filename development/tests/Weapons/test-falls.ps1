$ErrorActionPreference='Stop'
$s=Get-Content "$PSScriptRoot/../../../scripts/ReloaderPlugins/Plugins/Misc/Code/Weapons/WeaponsPlugin.cs" -Raw
function Get-Section($a,$b){
$i=$s.IndexOf($a)
$s.Substring($i,$s.IndexOf($b,$i)-$i)
}
$core=Get-Section 'private NativeCheckboxItem _looseFalls' 'public sealed class FallSettings'
$core+=Get-Section 'private void UpdateLooseFalls()' 'private void OnToggleSlipperyRagdoll'
Add-Type -ReferencedAssemblies 'System.Numerics.dll' -IgnoreWarnings -WarningAction SilentlyContinue -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Numerics;
public class FallTest{
$core
class Model{public int Hash; public Model(string s){Hash=s.GetHashCode();}
 public void GetDimensions(out Vector3 min,out Vector3 max){max=new Vector3(5,.5f,.5f);min=-max;}}
class Entity{public int Handle,Contact;public Vector3 Position,Velocity;public bool IsPositionFrozen,Attached; public bool Exists(){return true;}}
class Prop:Entity{public Model Model=new Model("prop_log_03");
 public Vector3 RightVector=Vector3.UnitX,ForwardVector=Vector3.UnitY;
 public Vector3 GetOffsetPosition(Vector3 offset){return Position+offset;}}
class Vehicle:Entity{}
class Ped:Entity{
 public bool IsDead,IsRagdoll,IsFalling,CanRagdoll,IsHuman=true;
 public Vehicle CurrentVehicle;
 public Entity GroundEntity;
 public Vector3 Rotation=Vector3.UnitY,Push;
 public int Hits;
 public bool IsInVehicle(){return CurrentVehicle!=null;}
 public void ApplyWorldForceWorldOffset(Vector3 v,params object[] args){Hits++;Push=v;}
}
enum ForceType{InternalImpulse}
enum RagdollComponent{Spine3}
enum Hash{IS_ENTITY_ATTACHED,SET_PED_TO_RAGDOLL}
class NativeCheckboxItem{public bool Checked=true;}
static Vector3 RotationToDirection(Vector3 v){return v;}
static bool AreEntitiesTouching(Entity a,Entity b){return a.Contact==b.Handle;}
class PluginLog{public static void Error(string s,Exception e){throw e;} public static void Error(string s,string t){}}
enum IntersectFlags { Map=1, Objects=16 }
class Ray {public Entity HitEntity;}
class Game{public static int GameTime;public class Player{public static Ped Character;}}
class World{
 public static Ray Raycast(Vector3 a,Vector3 b,IntersectFlags flags,Ped p){
 return new Ray{HitEntity=p.Handle>=200 && logs[0].Model.Hash==new Model("box").Hash?logs[0]:null};
 }
 public static Prop[] logs;
 public static Ped[] actors;
 public static Prop[] GetNearbyProps(Vector3 v,float r){return logs;}
 public static Ped[] GetNearbyPeds(Vector3 v,float r){return actors;}
}
class Function{
 public static T Call<T>(Hash h,int id){
 foreach(var obj in World.logs)if(obj.Handle==id)return (T)(object)obj.Attached;
 throw new Exception("unknown prop");
 }
 public static HashSet<int> refused=new HashSet<int>();
 public static void Call(Hash h,int id,params object[] args){
 if(id>=203 && refused.Add(id))return;
 foreach(var p in World.actors)if(p.Handle==id && p.CanRagdoll)p.IsRagdoll=true;
 }
}
void Tick(){Game.GameTime+=20;UpdateLooseFalls();}
public static string Run(){
 foreach(bool drive in new[]{true,false}){
 foreach(bool box in new[]{true,false}){
 foreach(string mode in new[]{"frozen","attached","still","drift","impact"}){
 Function.refused.Clear();
 var t=new FallTest();t._looseFalls=new NativeCheckboxItem();
 var player=Game.Player.Character=new Ped{Handle=99};
 Entity source=player;
 if(drive)source=player.CurrentVehicle=new Vehicle{Handle=98};
 var log=new Prop{Handle=20};var other=new Prop{Handle=21,Position=new Vector3(0,2,0)};
 var extension=new Prop{Handle=22,Position=new Vector3(10,0,0)};
 World.logs=new[]{log,other,extension};
 log.IsPositionFrozen=mode=="frozen";
 log.Attached=mode=="attached";
 if(mode=="drift")log.Velocity=Vector3.UnitX;
 if(box)foreach(var obj in World.logs)obj.Model=new Model("box");
 var a=new Ped{Handle=1,GroundEntity=log};
 var b=new Ped{Handle=2,GroundEntity=log,CanRagdoll=true,Rotation=-Vector3.UnitY};
 var c=new Ped{Handle=3,GroundEntity=other};
 var actors=new List<Ped>{player,a,b,c};
 for(int i=0;i<18;i++)actors.Add(new Ped{Handle=200+i,Contact=box && i<10?0:20,Position=new Vector3(-4+i,0,1.5f)});
 World.actors=actors.ToArray();
 for(int i=0;i<20;i++)t.Tick();
 if(a.IsRagdoll||b.IsRagdoll||c.IsRagdoll)throw new Exception("early");
 a.GroundEntity=null;a.IsFalling=true;source.Contact=20;
 t.Tick();
 if(a.IsRagdoll || b.IsRagdoll)throw new Exception("touch alone");
 for(int i=0;i<30;i++){
 if(mode=="drift")log.Position+=Vector3.UnitX*.02f;
 else if(mode!="still" && i==0)log.Position+=Vector3.UnitX*.12f;
 if(i==6)a.Velocity=Vector3.UnitZ*6;
 t.Tick();
 if(i==0 && mode=="impact" && (!a.IsRagdoll || !b.IsRagdoll || !actors[6].IsRagdoll))throw new Exception("not same frame");
 if(i==6 && mode=="impact" && a.Velocity.Z>0)throw new Exception("launch");
 }
 if(mode!="impact"){
 foreach(var actor in actors)if(actor.Hits!=0 || actor.IsRagdoll)throw new Exception(mode);
 continue;
 }
 if(a.Hits!=1||b.Hits!=1||c.Hits!=0||a.Push.Y>=0||b.Push.Y<=0||a.Push.Z!=0||player.IsRagdoll)throw new Exception("contact");
 for(int i=4;i<actors.Count;i++)if(actors[i].Hits!=1)throw new Exception("missed rider "+i);
 t.EndAllFalls();
 if(a.CanRagdoll||!b.CanRagdoll)throw new Exception("restore");
 }
 }
 }
 return "PASS: frozen, attached, still, drift, launch cap, 20 riders, 15 rejected first requests, boxes and logs, foot and vehicle, adjacent support, held contact, cleanup";
}
}
"@
[FallTest]::Run()
