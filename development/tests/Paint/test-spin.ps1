$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot/../../..").Path
$settings = Get-Content "$repo/development/config/modpack.local.json" -Raw | ConvertFrom-Json
$dll = Join-Path $settings.GameDirectory 'ScriptHookVDotNet3.dll'
[void][Reflection.Assembly]::LoadFrom($dll)
$spin = Get-Content "$repo/scripts/ReloaderPlugins/Plugins/Templates/Code/PaintPlugin.PresetSpin.cs" -Raw
$step = [regex]::Match($spin,'float degrees = [^;]+;\s+var step = [^;]+;').Value.Replace('Game.LastFrameTime','dt')
$rotation = [regex]::Match($spin,'entity.Quaternion = [^;]+;').Value.Replace('entity.Quaternion','q')
$rates = [regex]::Match($spin,'int\[\] SpinSpeeds = [^;]+;').Value
Add-Type -ReferencedAssemblies $dll -TypeDefinition @"
using System;
using GTA.Math;
public class SpinTest {
    public static int Run() {
        $rates
        int count = 0;
        foreach(int rate in SpinSpeeds)
        foreach(int direction in new[]{-1,1})
        foreach(int fps in new[]{30,60,144}) {
            float dt = 1f/fps, _spinRate = rate*direction;
            var tilt = Quaternion.RotationAxis(new Vector3(1,0,0),0.8f);
            var q = tilt;
            for(int frame=1; frame<=fps; frame++) {
                $step
                $rotation
                double a = frame*dt*_spinRate*Math.PI/180;
                var expected = tilt * new Vector3((float)Math.Cos(a),(float)Math.Sin(a),0);
                if ((q*new Vector3(1,0,0)-expected).Length()>0.001f ||
                    (q*Vector3.WorldUp-tilt*Vector3.WorldUp).Length()>0.001f)
                    throw new Exception("Spin mismatch "+fps+" "+_spinRate);
                count++;
            }
        }
        return count;
    }
}
"@
[SpinTest]::Run()
'PASS spin math'
