$ErrorActionPreference = 'Stop'
$dir = Join-Path $PSScriptRoot '../../../scripts/ReloaderPlugins/Plugins/Templates/Code'
$src = Get-Content "$dir/PaintPlugin.MotorcyclePassengers.cs" -Raw
$a = $src.IndexOf('if (vehicle != null && vehicle.Exists()')
$b = $src.IndexOf('targets.Add(vehicle);',$a)
$filter = $src.Substring($a,$b-$a)
Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
public class PassengerFilterTest {
    enum Hash { IS_THIS_MODEL_A_BIKE, IS_THIS_MODEL_A_BICYCLE, GET_VEHICLE_MAX_NUMBER_OF_PASSENGERS }
    class Function {
        public static T Call<T>(Hash key,int id) {
            if(key==Hash.GET_VEHICLE_MAX_NUMBER_OF_PASSENGERS) return (T)(object)id;
            return (T)(object)(key==Hash.IS_THIS_MODEL_A_BIKE ? id<=2 : id==2);
        }
    }
    public int HashCode, Handle;
    public bool IsDead, LegacyPassengerBikes;
    public bool Exists() { return true; }
    public class ModelInfo { public int Hash; }
    public ModelInfo Model = new ModelInfo();
    static int Count(bool legacy,params int[] ids) {
        var selected=new HashSet<int>(ids);
        var preset=new PassengerFilterTest {LegacyPassengerBikes=legacy};
        int n=0;
        foreach(int id in new[]{1,1,2,3,3,4,5,6}) {
            var vehicle=new PassengerFilterTest {Handle=id==5?0:1,IsDead=id==6};
            vehicle.Model.Hash=id;
            $filter n++;
        }
        return n;
    }
    public static void Run() {
        if(Count(true)!=2 || Count(false)!=0 || Count(false,1)!=2 || Count(false,3,4)!=3 ||
           Count(true,4)!=1 || Count(false,5,6)!=0 || Count(false,1,3,4,4)!=5)
            throw new Exception("Unexpected selection");
    }
}
"@
[PassengerFilterTest]::Run()
'PASS passenger selection'
