using System;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Unlocks;

namespace TowerPair.Local;
internal static partial class PairMenu
{
    private static bool OwnEmpty(StartRunLobby lobby)
    {
        // A local party uses a standard multiplayer save. Do not silently
        // turn a daily, custom, Dread or Blitz run into a standard one.
        if(lobby.GameMode!=MegaCrit.Sts2.Core.Runs.GameMode.Standard || lobby.Modifiers is {Count:>0})return false;
        if(lobby.Players.Count!=1 || lobby.LocalPlayer.isReady || lobby.LocalPlayer.id!=lobby.NetService.NetId)return false;
        if(lobby.NetService.Type==NetGameType.Singleplayer)return true;
        return lobby.NetService is NetHostGameService host && GameApi.Empty(host)
            && host.NetHost!=null && !host.NetHost.ConnectedPeerIds.Any();
    }
    private static bool OurRoom(StartRunLobby lobby)=>lobby.NetService is NetHostGameService {NetHost: SeatLink {PrivateRoom:true}} &&
        lobby.Players.Count is >=2 and <=SeatLink.Capacity && lobby.Players[0].id==lobby.NetService.NetId &&
        lobby.Players.Skip(1).Select((p,i)=>p.id==SeatLink.IdAt(i+1)).All(valid=>valid);

    internal static void ShowSeat(NCharacterSelectScreen view)
    {
        if(!view.IsVisibleInTree() || view.Lobby is not {} lobby)return;
        bool have=OurRoom(lobby);
        bool allowed=have || OwnEmpty(lobby);
        bool occupied=!have && SaveManager.Instance.HasMultiplayerRunSave;
        var pane=view.GetNodeOrNull<PanelContainer>("PairJoin");
        if(!allowed)
        {
            if(pane!=null)pane.Visible=false;
            return;
        }
        if(have && view._remotePlayerContainer?._inviteButton is {} friends)friends.Visible=false;
        if(pane!=null && pane.GetMeta("session").AsInt64()==(long)lobby.GetHashCode() &&
            pane.GetMeta("have").AsBool()==have && pane.GetMeta("occupied").AsBool()==occupied &&
            pane.GetMeta("seats").AsInt32()==lobby.Players.Count)
        {pane.Visible=!lobby.LocalPlayer.isReady;return;}
        if(pane!=null){view.RemoveChild(pane);pane.QueueFree();}
        var list=new UnlockState(SaveManager.Instance.Progress).Characters.Where(c=>Short(c.Id.Entry)!=c.Id.Entry).ToList();
        if(list.Count==0)return;
        pane=new PanelContainer{Name="PairJoin"};
        pane.SetMeta("session",lobby.GetHashCode());
        pane.SetMeta("have",have);
        pane.SetMeta("seats",lobby.Players.Count);
        pane.SetMeta("occupied",occupied);
        var style=new StyleBoxFlat{BgColor=new Color("#112631f5"),BorderColor=new Color("#658c87")};
        style.SetCornerRadiusAll(10);style.SetBorderWidthAll(1);style.SetContentMarginAll(7);
        pane.AddThemeStyleboxOverride("panel",style);
        var stack=new VBoxContainer();pane.AddChild(stack);
        if(have)
        {
            PartyEditor(view,lobby,pane,stack,list);
            return;
        }
        var row=new HBoxContainer();row.AddThemeConstantOverride("separation",8);stack.AddChild(row);
        var choose=new OptionButton{Name="AddRole",CustomMinimumSize=new Vector2(162,43)};
        var add=new Button{Name="AddCompanion",Text=occupied?"继续双排":"添加 AI",
            CustomMinimumSize=new Vector2(occupied?180:111,43)};
        var font=new SystemFont{FontNames=new[]{"Microsoft YaHei UI","Microsoft YaHei","Noto Sans CJK SC"}};
        foreach(var control in new Control[]{choose,add})
        {
            row.AddChild(control);
            control.AddThemeFontOverride("font",font);control.AddThemeFontSizeOverride("font_size",20);
            control.AddThemeColorOverride("font_color",new Color("#e5ede8"));
        }
        choose.GetPopup().AddThemeFontOverride("font",font);choose.GetPopup().AddThemeFontSizeOverride("font_size",20);
        foreach(var c in list)choose.AddItem(Short(c.Id.Entry));
        choose.Select(Math.Max(0,list.FindIndex(c=>c.Id.Entry==LastRole)));
        choose.Visible=!occupied;choose.Disabled=occupied;
        add.TooltipText=occupied?"你还有一局本地组队，点这里带着原队友继续。新阵容等这局结束后再选。":
#if BUNDLED_MODEL
            "转为本地组队，保留当前角色。可带 1 至 3 位 AI 队友。";
#else
            "转为本地双人组队，保留当前角色。";
#endif
        add.Pressed+=()=> Entry.Guard(()=>{
            if(view.Lobby!=lobby || lobby.LocalPlayer.isReady || view._stack.Peek()!=view ||
               (uint)choose.Selected>=(uint)list.Count)return;
            if(occupied)
            {
                if(!OwnEmpty(lobby) || !SaveManager.Instance.HasMultiplayerRunSave)return;
                var id=lobby.LocalPlayer.id;
                var saved=SaveManager.Instance.LoadAndCanonicalizeMultiplayerRunSave(id);
                if(!saved.Success || !SeatLink.IsParty(saved.SaveData,id))
                {
                    add.Text="请从多人游戏读档";add.Disabled=true;
                    add.TooltipText="这份存档需要用原来的多人游戏入口恢复。";
                    return;
                }
                if(view.Lobby!=lobby || !OwnEmpty(lobby) || view._stack.Peek()!=view)return;
                var stack=view._stack;
                add.Disabled=true;
                stack.Pop();
                if(stack.Peek() is NSingleplayerSubmenu)stack.Pop();
                var resume=stack.Peek() as NMultiplayerSubmenu ?? NGame.Instance!.MainMenu!.OpenMultiplayerSubmenu();
                resume.StartHost(saved.SaveData);
                Entry.Log("Resume from selection");
                return;
            }
            var ai=list[choose.Selected];
            if(!OwnEmpty(lobby) || SaveManager.Instance.HasMultiplayerRunSave)return;
            var selected=view._selectedButton;
            int difficulty=lobby.Ascension;
            var wire=SeatLink.Create();
            // Disconnect only after the owner clicks Add, and only for a lobby without a real peer.
            view._remotePlayerContainer?.Cleanup();
            view._ascensionPanel.Cleanup();
            view.CleanUpLobby(true);
            LastRole=ai.Id.Entry;
            view.InitializeMultiplayerAsHost(wire.Service,SeatLink.Capacity);
            view.OnSubmenuOpened();
            if(selected!=null && !selected.IsLocked)selected.Select();
            int asc=Math.Min(difficulty,GameApi.MaxDifficulty(view.Lobby!.LocalPlayer));
            view._ascensionPanel.SetAscensionLevel(asc);
            GameApi.Difficulty(view.Lobby,asc);
            AddSeat(view,wire,ai);
            Entry.Log($"Selection switched to local player={view.Lobby.LocalPlayer.character.Id.Entry} A{view.Lobby.Ascension}");
        });
        view.AddChild(pane);
        pane.Position=new Vector2(24,304);
        Entry.Log("Join button "+add.Text+" type="+lobby.NetService.Type+" "+pane.GetGlobalRect());
    }
}
