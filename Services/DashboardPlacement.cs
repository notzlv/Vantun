using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Graphics;
using XrayUI.Helpers;

namespace XrayUI.Services;

// Local window geometry only. No account, monitor identifier, server or route information.
internal static class DashboardPlacement
{
    internal static readonly string FilePath=Path.Combine(AppPaths.LocalAppDataDir,"window-placement.json");
    internal static bool Valid(RectInt32 r) =>
        r.Width is >= 300 and <= 20000 && r.Height is >= 180 and <= 16000 &&
        r.X is > -30000 and < 30000 && r.Y is > -30000 and < 30000;
    internal static RectInt32? Read()
    {
        try
        {
            var info=new FileInfo(FilePath);
            if(!info.Exists || info.Length is 0 or > 1024) return null;
            using var doc=JsonDocument.Parse(File.ReadAllText(info.FullName));
            var a=doc.RootElement;
            if (a.ValueKind != JsonValueKind.Array || a.GetArrayLength()!=4) return null;
            var r=new RectInt32(a[0].GetInt32(),a[1].GetInt32(),a[2].GetInt32(),a[3].GetInt32());
            return Valid(r) ? r : null;
        }
        catch(Exception) { return null; }
    }
    internal static RectInt32 Fit(RectInt32 requested,RectInt32 work,int minWidth,int minHeight)
    {
        int w=Math.Clamp(requested.Width, Math.Min(minWidth,work.Width),work.Width);
        int h=Math.Clamp(requested.Height,Math.Min(minHeight,work.Height),work.Height);
        bool intersects=requested.X < (long)work.X+work.Width && (long)requested.X+requested.Width>work.X &&
                        requested.Y < (long)work.Y+work.Height && (long)requested.Y+requested.Height>work.Y;
        return new RectInt32(intersects ? Math.Clamp(requested.X,work.X,work.X+work.Width-w) : work.X+(work.Width-w)/2,
                             intersects ? Math.Clamp(requested.Y,work.Y,work.Y+work.Height-h) : work.Y+(work.Height-h)/2,w,h);
    }
}
