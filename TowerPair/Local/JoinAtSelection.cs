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
        if(lobby.Players.Count!=1 || lobby.LocalPlayer.isReady || lobby.LocalPlayer.id!=lobby.NetService.NetId)return false;
        if(lobby.NetService.Type==NetGameType.Singleplayer)return true;
        return lobby.NetService is NetHostGameService host && host.ConnectedPeers.Count==0
            && host.NetHost!=null && !host.NetHost.ConnectedPeerIds.Any();
    }
    private static bool OurRoom(StartRunLobby lobby)=>lobby.NetService is NetHostGameService {NetHost: SeatLink {PrivateRoom:true}} &&
        lobby.Players.Count==2 && lobby.Players[1].id==SeatLink.Companion;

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
            pane.GetMeta("have").AsBool()==have && pane.GetMeta("occupied").AsBool()==occupied)
        {pane.Visible=!lobby.LocalPlayer.isReady;return;}
        if(pane!=null){view.RemoveChild(pane);pane.QueueFree();}
        var list=new UnlockState(SaveManager.Instance.Progress).Characters.Where(c=>Short(c.Id.Entry)!=c.Id.Entry).ToList();
        if(list.Count==0)return;
        pane=new PanelContainer{Name="PairJoin"};
        pane.SetMeta("session",lobby.GetHashCode());
        pane.SetMeta("have",have);
        pane.SetMeta("occupied",occupied);
        var style=new StyleBoxFlat{BgColor=new Color("#112631f5"),BorderColor=new Color("#658c87")};
        style.SetCornerRadiusAll(10);style.SetBorderWidthAll(1);style.SetContentMarginAll(7);
        pane.AddThemeStyleboxOverride("panel",style);
        var stack=new VBoxContainer();pane.AddChild(stack);
        var row=new HBoxContainer();row.AddThemeConstantOverride("separation",8);stack.AddChild(row);
        var choose=new OptionButton{Name="AddRole",CustomMinimumSize=new Vector2(162,43)};
        var add=new Button{Name="AddCompanion",Text=occupied?"继续双排":have?"换队友":"添加 AI",
            CustomMinimumSize=new Vector2(occupied?180:111,43)};
        var font=new SystemFont{FontNames=new[]{"Microsoft YaHei UI","Microsoft YaHei","Noto Sans CJK SC"}};
        foreach(var control in new Control[]{choose,add})
        {
            row.AddChild(control);
            control.AddThemeFontOverride("font",font);control.AddThemeFontSizeOverride("font_size",20);
            control.AddThemeColorOverride("font_color",new Color("#e5ede8"));
        }
        choose.GetPopup().AddThemeFontOverride("font",font);choose.GetPopup().AddThemeFontSizeOverride("font_size",20);
#if BUNDLED_MODEL
        if(have)
        {
            var entry=new HBoxContainer();
            entry.AddThemeConstantOverride("separation",8);stack.AddChild(entry);
            var caption=new Label{Text="种子",CustomMinimumSize=new Vector2(54,36),HorizontalAlignment=HorizontalAlignment.Center};
            var seed=new LineEdit{Name="PairSeed",PlaceholderText="留空随机",Text=lobby.Seed??"",
                CustomMinimumSize=new Vector2(212,36),SizeFlagsHorizontal=Control.SizeFlags.ExpandFill,
                MaxLength=32,ClearButtonEnabled=true,TooltipText="可粘贴种子复玩，仅对这次本地双排生效。"};
            foreach(var c in new Control[]{caption,seed})
            {
                entry.AddChild(c);c.AddThemeFontOverride("font",font);c.AddThemeFontSizeOverride("font_size",18);
                c.AddThemeColorOverride("font_color",new Color("#e5ede8"));
            }
            seed.TextChanged+=text=>{
                if(view.Lobby!=lobby || !OurRoom(lobby) || lobby.LocalPlayer.isReady || view._stack.Peek()!=view)return;
                // Only this offline lobby. The standard character screen has no
                // shared seed editor. Never set the game's global seed override.
                lobby.Seed=string.IsNullOrWhiteSpace(text)?null:SeedHelper.CanonicalizeSeed(text);
            };
            seed.TextSubmitted+=_=>seed.ReleaseFocus();
        }
#endif
        foreach(var c in list)choose.AddItem(Short(c.Id.Entry));
        choose.Select(Math.Max(0,list.FindIndex(c=>c.Id.Entry==LastRole)));
        choose.Visible=!occupied;choose.Disabled=occupied;
        add.TooltipText=occupied?"你还有一局双排，点这里带着原队友继续。新阵容等这局结束后再选。":
            have?"替换第二位角色，你选的角色不变。":"转为本地双排，保留当前角色。此后仅使用本机 AI 队友。";
        add.Pressed+=()=> Entry.Guard(()=>{
            if(view.Lobby!=lobby || lobby.LocalPlayer.isReady || view._stack.Peek()!=view ||
               (uint)choose.Selected>=(uint)list.Count)return;
            if(occupied)
            {
                if(!OwnEmpty(lobby) || !SaveManager.Instance.HasMultiplayerRunSave)return;
                var id=lobby.LocalPlayer.id;
                var saved=SaveManager.Instance.LoadAndCanonicalizeMultiplayerRunSave(id);
                if(!saved.Success || saved.SaveData?.Players.Count!=2 || saved.SaveData.Players[0].NetId!=id ||
                    saved.SaveData.Players[1].NetId!=SeatLink.Companion)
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
            if(OurRoom(lobby))
            {
                LastRole=ai.Id.Entry;
                lobby.ChangeCharacter(SeatLink.Companion,ai,false);
                lobby.HandlePlayerReadyMessage(new LobbyPlayerSetReadyMessage{ready=true},SeatLink.Companion);
                Entry.Log("Change companion "+LastRole);
                return;
            }
            if(!OwnEmpty(lobby) || SaveManager.Instance.HasMultiplayerRunSave)return;
            var selected=view._selectedButton;
            int difficulty=lobby.Ascension;
            var wire=SeatLink.Create();
            // Disconnect only after the owner clicks Add, and only for a lobby without a real peer.
            view._remotePlayerContainer?.Cleanup();
            view._ascensionPanel.Cleanup();
            view.CleanUpLobby(true);
            LastRole=ai.Id.Entry;
            view.InitializeMultiplayerAsHost(wire.Service,2);
            view.OnSubmenuOpened();
            if(selected!=null && !selected.IsLocked)selected.Select();
            int asc=Math.Min(difficulty,view.Lobby!.LocalPlayer.maxStandardAscension);
            view._ascensionPanel.SetAscensionLevel(asc);
            view.Lobby.SetAscensionInternal(asc,true);
            AddSeat(view,wire,ai);
            Entry.Log($"Selection switched to local player={view.Lobby.LocalPlayer.character.Id.Entry} A{view.Lobby.Ascension}");
        });
        view.AddChild(pane);
        pane.Position=new Vector2(24,304);
        Entry.Log("Join button "+add.Text+" type="+lobby.NetService.Type+" "+pane.GetGlobalRect());
    }
}
