#if BUNDLED_MODEL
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
    // Keep the native standard, daily, blitz and custom buttons exactly as they are.
    internal static void ModeEntry(NMainMenu main,NSubmenu screen)
    {
        if(!screen.IsVisibleInTree())return;
        var button=screen.GetNodeOrNull<Button>("TowerPairMode");
        if(NModalContainer.Instance?.OpenModal!=null)
        {
            if(button!=null)button.Visible=false;
            return;
        }
        if(button==null)
        {
            button=new Button
            {
                Name="TowerPairMode",CustomMinimumSize=new Vector2(244,58),
                FocusMode=Control.FocusModeEnum.None,MouseDefaultCursorShape=Control.CursorShape.PointingHand,
                Visible=false
            };
            var font=new SystemFont{FontNames=new[]{"Microsoft YaHei UI","Microsoft YaHei","Noto Sans CJK SC","SimHei"},FontWeight=650};
            button.AddThemeFontOverride("font",font);button.AddThemeFontSizeOverride("font_size",26);
            button.AddThemeColorOverride("font_color",new Color("#ffde92"));
            button.AddThemeColorOverride("font_hover_color",new Color("#fff1b6"));
            button.AddThemeStyleboxOverride("normal",HomeStyle("#10323bf6","#72bdb1"));
            button.AddThemeStyleboxOverride("hover",HomeStyle("#21535a","#ffdb8b"));
            button.AddThemeStyleboxOverride("pressed",HomeStyle("#0c2129","#edd496"));
            button.Pressed+=()=>Entry.Guard(()=>OpenMode(main,screen,button));
            screen.AddChild(button);
        }
        bool opened=!button.Visible;
        bool saved=SaveManager.Instance.HasMultiplayerRunSave;
        if(opened || !button.HasMeta("saved") || button.GetMeta("saved").AsBool()!=saved)
        {
            button.SetMeta("saved",saved);
            button.Text=saved?"继续 AI 双排  ›":"AI 双排  ›";
            button.TooltipText=saved?"回到上一局本地双排，保留其他联机存档":"你选一个角色，再选一位 AI 队友。只开一个游戏窗口。";
            button.Visible=true;button.ResetSize();
        }
        var bounds=screen.GetViewportRect().Size;
        var standard=screen is NSingleplayerSubmenu one ? one._standardButton :
            ((NMultiplayerHostSubmenu)screen)._standardButton;
        float top=standard?.GetGlobalRect().Position.Y??0;
        float y=Mathf.Clamp(((top>button.Size.Y+24?top:bounds.Y*.16f)-button.Size.Y)*.5f,12,86);
        button.GlobalPosition=new Vector2((bounds.X-button.Size.X)/2,y).Round();
        if(opened)Entry.Log("Mode entry "+screen.GetType().Name+" "+button.Text+" "+button.GetGlobalRect());
    }

    private static void OpenMode(NMainMenu main,NSubmenu screen,Button button)
    {
        if(NGame.Instance?.MainMenu!=main || main.SubmenuStack.Peek()!=screen || !button.IsVisibleInTree() ||
           NModalContainer.Instance?.OpenModal!=null)return;
        // Switch screens only on this explicit click. Never start a Steam lobby.
        NMultiplayerSubmenu BackToLobby()
        {
            button.Visible=false;
            screen._stack.Pop();
            return main.SubmenuStack.Peek() as NMultiplayerSubmenu ?? main.OpenMultiplayerSubmenu();
        }
        if(SaveManager.Instance.HasMultiplayerRunSave)
        {
            var local=PlatformUtil.GetLocalPlayerId(PlatformUtil.PrimaryPlatform);
            var saved=SaveManager.Instance.LoadAndCanonicalizeMultiplayerRunSave(local);
            if(!saved.Success || saved.SaveData?.Players.Count!=2 || saved.SaveData.Players[0].NetId!=local ||
                saved.SaveData.Players[1].NetId!=SeatLink.Companion)
            {
                button.Text="已有联机存档";
                button.TooltipText="请从多人模式继续原来的联机局，或换个游戏档案开 AI 双排。";
                return;
            }
            BackToLobby().StartHost(saved.SaveData);
            Entry.Log("Resume from mode selection");
            return;
        }
        var roles=new UnlockState(SaveManager.Instance.Progress).Characters.Where(c=>Short(c.Id.Entry)!=c.Id.Entry).ToList();
        if(roles.Count==0){button.Text="请先解锁角色";return;}
        var chosen=roles.FirstOrDefault(c=>c.Id.Entry==LastRole)??roles[0];
        LastRole=chosen.Id.Entry;
        Start(BackToLobby(),chosen);
        Entry.Log("New team from mode selection");
    }
}
#endif
