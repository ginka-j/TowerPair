using System;
using Godot;

namespace TowerPair.Tests;

public static partial class PlayLeft
{
    static string lastLines="";
    static ulong changed;
    static int wrappedTargets;
    static void CheckLayout(CanvasLayer hud,PanelContainer box,string tip,string partner,ulong now)
    {
        var lines=tip+"|"+partner;
        if(lastLines!=lines){lastLines=lines;changed=now;return;}
        if(now<changed+90 || !box.IsVisibleInTree())return;
        if(!box.GetViewportRect().Encloses(box.GetGlobalRect()))throw new Exception("offscreen HUD "+box.GetGlobalRect());
        foreach(var name in new[]{"Tip","Partner"})
        {
            var line=(Label)box.FindChild(name,true,false);
            if(!line.IsVisibleInTree() || !line.Text.Contains("→"))continue;
            var rect=line.GetGlobalRect();
            var count=line.GetLineCount();
            bool grouped=name=="Partner" && seatsWanted>2;
            if(grouped)
            {
                var rows=line.Text.Split('\n');
                if(rows.Length!=seatsWanted-1)throw new Exception("missing companion rows");
                for(int i=0;i<rows.Length;i++)if(!rows[i].StartsWith($"{i+2}P "))throw new Exception("wrong teammate order");
            }
            if(line.ClipText || (!grouped && !line.Text.Contains("\n→ ")) || count<2 || line.GetVisibleLineCount()<count ||
               line.GetCombinedMinimumSize().Y>line.Size.Y+1 || !box.GetGlobalRect().Encloses(rect))
                throw new Exception($"target clipped on {name}: {line.Text} visible={line.GetVisibleLineCount()}/{count} rect={rect}");
            if(line.Text.Contains("血 · "))
            {
                if(!line.Text.Contains("左边") && !line.Text.Contains("右边") && !line.Text.Contains("中间") && !line.Text.Contains("左起"))
                    throw new Exception("missing formation on test encounter");
                ++wrappedTargets;
                Log($"Target {name} {line.Text.Replace("\n"," / ")} visible={line.GetVisibleLineCount()}/{count} {rect}");
            }
        }
    }
}
