using System;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Unlocks;
namespace TowerPair.Local;

internal static partial class PairMenu
{
    private const string HomeId="TowerPairStart";
    private static StyleBoxFlat HomeStyle(string fill,string stroke)
    {
        var s=new StyleBoxFlat {BgColor=new Color(fill),BorderColor=new Color(stroke)};
        s.SetBorderWidthAll(2);s.SetCornerRadiusAll(12);s.SetContentMarginAll(7);
        return s;
    }
    internal static void Home(NMainMenu main)
    {
        var native=main._multiplayerButton;
        var start=main.GetNodeOrNull<Button>(HomeId);
        if(!main.IsVisibleInTree() || main.SubmenuStack==null || main.SubmenuStack.Peek()!=null ||
            native==null || !native.IsVisibleInTree() || NModalContainer.Instance?.OpenModal!=null)
        {
            if(start!=null)start.Visible=false;
            return;
        }
        if(start==null)
        {
            start=new Button{Name=HomeId,Visible=false,CustomMinimumSize=new Vector2(202,51),
                FocusMode=Control.FocusModeEnum.None,MouseDefaultCursorShape=Control.CursorShape.PointingHand};
            var face=new SystemFont{FontNames=new[]{"Microsoft YaHei UI","Microsoft YaHei","Noto Sans CJK SC","SimHei"},FontWeight=650};
            start.AddThemeFontOverride("font",face);start.AddThemeFontSizeOverride("font_size",24);
            start.AddThemeColorOverride("font_color",new Color("#ffde92"));
            start.AddThemeColorOverride("font_hover_color",new Color("#fff1b6"));
            start.AddThemeStyleboxOverride("normal",HomeStyle("#10323bf6","#72bdb1"));
            start.AddThemeStyleboxOverride("hover",HomeStyle("#21535a","#ffdb8b"));
            start.AddThemeStyleboxOverride("pressed",HomeStyle("#0c2129","#edd496"));
            start.Pressed+=()=>Entry.Guard(()=>FromHome(main,start));
            main.AddChild(start);
        }
        bool opening=!start.Visible;
        if(opening)
        {
            bool resume=SaveManager.Instance.HasMultiplayerRunSave;
#if BUNDLED_MODEL
            start.Text=resume?"继续 AI 组队  ›":"AI 双排 · 2–4 人  ›";
            start.TooltipText=resume?"回到上次的队伍，不会放弃已有存档":"可带 1 至 3 位 AI 队友，自己打或开全自动。";
#else
            start.Text=resume?"继续 AI 组队  ›":"AI 双排  ›";
            start.TooltipText=resume?"回到上次的队伍":"和一位 AI 队友开局。";
#endif
            start.Visible=true;start.ResetSize();
        }
        var anchor=native.GetGlobalRect();
        var bounds=main.GetViewportRect().Size;
        float x=anchor.GetCenter().X+Mathf.Clamp(anchor.Size.X*.5f,114,175)+16;
        float y=anchor.GetCenter().Y-start.Size.Y*.5f;
        start.GlobalPosition=new Vector2(x,y).Round().Clamp(Vector2.One*10,(bounds-start.Size-Vector2.One*10).Max(Vector2.One*10));
        if(opening)Entry.Log("Home "+start.Text+" "+start.GetGlobalRect()+" multiplayer="+anchor);
    }
    private static void FromHome(NMainMenu main,Button button)
    {
        if(NGame.Instance?.MainMenu!=main || !button.IsVisibleInTree() ||
            main.SubmenuStack.Peek()!=null || NModalContainer.Instance?.OpenModal!=null)return;
        if(SaveManager.Instance.HasMultiplayerRunSave)
        {
            var local=PlatformUtil.GetLocalPlayerId(PlatformUtil.PrimaryPlatform);
            var saved=SaveManager.Instance.LoadAndCanonicalizeMultiplayerRunSave(local);
            if(!saved.Success || !SeatLink.IsParty(saved.SaveData,local))
            {
                button.Text="已有联机存档";
                button.TooltipText="请在多人模式里继续原来的联机局，或切换游戏档案后再开 AI 双排。原存档会保留。";
                Entry.Log("Found unrelated multiplayer save, preserving it");return;
            }
            button.Visible=false;
            main.OpenMultiplayerSubmenu().StartHost(saved.SaveData);
            Entry.Log("Resume from home");return;
        }
        var choices=new UnlockState(SaveManager.Instance.Progress).Characters
            .Where(c=>Short(c.Id.Entry)!=c.Id.Entry).ToList();
        if(choices.Count==0){button.Text="请先解锁角色";return;}
        var chosen=choices.FirstOrDefault(c=>c.Id.Entry==LastRole)??choices[0];
        button.Visible=false;LastRole=chosen.Id.Entry;
        Start(main.OpenMultiplayerSubmenu(),chosen);
        Entry.Log("New team from home");
    }
}
