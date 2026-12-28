$ErrorActionPreference = 'Stop'
$file = Join-Path $PSScriptRoot '../../../scripts/ReloaderPlugins/Plugins/Prefabs/Code/BowlingPortal.cs'
$src = [IO.File]::ReadAllText((Resolve-Path $file).Path)
$start = $src.IndexOf('public bool Near(')
$methods = $src.Substring($start, $src.IndexOf('public void Draw()', $start) - $start)
Add-Type -TypeDefinition @"
using System;
using System.Numerics;
public class PortalTest {
    Vector3 Center = new Vector3(12,-320,40);
    Vector3 Normal;
    float Radius = 5;
    $methods
    public static void Run() {
        var p = new PortalTest();
        for (int i=0; i<360; i++) {
            double t = i*Math.PI/180;
            var n = p.Normal = new Vector3((float)Math.Cos(t),(float)Math.Sin(t),0);
            var side = new Vector3(n.Y,-n.X,0);
            var c = p.Center;
            var a = c - n*30;
            var b = c + n*60;
            if (!p.Crossed(a,b) || !p.Crossed(b,a) || p.Crossed(a,a) || p.Crossed(a,c-n) ||
                p.Crossed(a+side*5.01f,b+side*5.01f) || !p.Crossed(a+side*4.99f,b+side*4.99f) ||
                p.Crossed(a+Vector3.UnitZ*6,b+Vector3.UnitZ*6) || !p.Crossed(a,c) || p.Crossed(c,b) ||
                !p.Crossed(a-side*8,b+side*16)) throw new Exception("Angle "+i);
        }
    }
}
"@ -ReferencedAssemblies System.Numerics.dll,System.Numerics.Vectors.dll
[PortalTest]::Run()
'3600 portal crossing checks passed'
