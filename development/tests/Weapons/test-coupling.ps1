$ErrorActionPreference='Stop'
$s=Get-Content "$PSScriptRoot/../../../scripts/ReloaderPlugins/Plugins/Misc/Code/Weapons/WeaponsPlugin.cs" -Raw
function Get-CouplingPart($a,$b){
$i=$s.IndexOf($a)
$s.Substring($i,$s.IndexOf($b,$i)-$i)
}
$core=Get-CouplingPart 'private static Vector3 Hitch' 'private readonly string _couplingPath'
$core+=Get-CouplingPart 'private bool _coupling;' 'private void InitCoupling'
$core+=Get-CouplingPart 'private static bool ValidRigPart' 'private readonly string _steeringPath'
Add-Type -ReferencedAssemblies 'System.Numerics.dll' -IgnoreWarnings -WarningAction SilentlyContinue -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Numerics;
public class CouplingTest {
$core
bool _unfreezeOnEntry;
class Ped{ public Vehicle CurrentVehicle; public bool Exists(){return true;} }
class Game{public static bool IsPaused; public static int GameTime;public class Player{public static Ped Character=new Ped();}}
class PluginLog {public static void Error(string s,Exception e){throw e;}}
enum VehicleClass{Commercial,Utility,Industrial}
class Model{public Tuple<Vector3,Vector3> Dimensions=Tuple.Create(Vector3.Zero,Vector3.Zero);}
class Vehicle{
 public int Handle;
 public Ped Driver;
 public bool IsPositionFrozen,IsTrailer,IsDead;
 public Vehicle TrailerVehicle,AttachedEntity;
 public bool IsAttachedToTrailer{get{return TrailerVehicle!=null;}}
 public Vector3 Position,ForwardVector=Vector3.UnitY,RightVector=Vector3.UnitX,Velocity;
 public float Speed;
 public Vector3 GetOffsetPosition(Vector3 v){return Position+v;}
 public Model Model=new Model();
 public VehicleClass ClassType;
 public bool Exists(){return true;}
}
static bool AreEntitiesTouching(Vehicle v,Vehicle t){return false;}
enum Hash{GET_ENTITY_BONE_INDEX_BY_NAME,GET_WORLD_POSITION_OF_ENTITY_BONE,DETACH_ENTITY,SET_TRAILER_LEGS_LOWERED,DETACH_VEHICLE_FROM_TRAILER,ATTACH_ENTITY_TO_ENTITY_PHYSICALLY,SET_TRAILER_LEGS_RAISED,SET_TRAILER_ATTACHMENT_ENABLED,ATTACH_VEHICLE_TO_TRAILER}
static Vehicle truck,box;
static int attempts,physical;
class Function{
 public static T Call<T>(Hash h,params object[] args){return (T)(object)(-1);}
 public static void Call(Hash h,params object[] args){
 if(h==Hash.ATTACH_VEHICLE_TO_TRAILER){attempts++;if((int)args[1]!=box.Handle)throw new Exception("wrong trailer");}
 if(h==Hash.ATTACH_ENTITY_TO_ENTITY_PHYSICALLY){physical++;box.AttachedEntity=truck;}
 if(h==Hash.DETACH_ENTITY)box.AttachedEntity=null;
 if(h==Hash.DETACH_VEHICLE_FROM_TRAILER)truck.TrailerVehicle=null;
 }
}
class World{public static Vehicle[] rows;public static Vehicle[] GetNearbyVehicles(Vector3 v,float r){return rows;}}
void Tick(int time){Game.GameTime=time;UpdateCoupling();}
public static void Run(){
 var t=new CouplingTest();
 var p=Game.Player.Character;
 truck=new Vehicle{Handle=1,Driver=p};
 p.CurrentVehicle=truck;
 box=new Vehicle{Handle=2,IsTrailer=true,Position=-Vector3.UnitY,IsPositionFrozen=true};
 var occupied=new Vehicle{Handle=3,IsTrailer=true,Position=-Vector3.UnitY*.6f};
 var other=new Vehicle{Handle=4,TrailerVehicle=occupied};
 World.rows=new[]{truck,box,occupied,other};
 t.Tick(100);t._coupling=true;t.Tick(200);t._unfreezeOnEntry=true;
 box.Position=Vector3.UnitY;t.Tick(300);
 box.Position=-Vector3.UnitY+Vector3.UnitX*2;t.Tick(400);
 if(attempts!=0)throw new Exception("ineligible");
 box.Position=-Vector3.UnitY;t.Tick(500);t.Tick(700);
 if(attempts!=1||physical!=0||box.IsPositionFrozen)throw new Exception("native request");
 t.Tick(800);t.Tick(820);
 if(physical!=1||t._link!=CouplingState.Physical)throw new Exception("fallback");
 t.Unhitch(truck);t.Tick(1100);
 if(attempts!=1||box.AttachedEntity!=null)throw new Exception("reconnect");
 box.Position=-Vector3.UnitY*5;t.Tick(1300);
 box.Position=-Vector3.UnitY;t.Tick(1500);
 truck.TrailerVehicle=box;t.Tick(1850);
 if(attempts!=2||physical!=1||t._link!=CouplingState.Native)throw new Exception("native success");
 truck.TrailerVehicle=null;t.Tick(2000);t.Tick(2200);
 if(attempts!=2)throw new Exception("native detach");
}
}
"@
[CouplingTest]::Run()
'PASS: selection, freeze, native, physical, detach and re-arm'
