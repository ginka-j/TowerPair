using System;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.Unlocks;

namespace TowerPair.Local;
internal enum Pacing { Assist, Wait, Quick }
internal static partial class PairMenu
{
    internal static Pacing Pace;
    internal static string LastRole="IRONCLAD";
    private static readonly string[] BotRoles={"IRONCLAD","SILENT","DEFECT"};
    private const string Panel="PairSetup";
    internal static string Short(string id) => id switch {
        "IRONCLAD"=>"战士","SILENT"=>"猎手","DEFECT"=>"机器人",
        "NECROBINDER"=>"亡灵契约师","REGENT"=>"储君","FOOL"=>"愚者", _=>id
    };
    internal static void Attach(NMultiplayerSubmenu menu)
    {
        if(!menu.IsVisibleInTree()) return;
        bool blocked=SaveManager.Instance.HasMultiplayerRunSave;
        var existing=menu.GetNodeOrNull<Control>(Panel);
        if(existing!=null) { existing.Visible=!blocked; return; }
        if (blocked) return;
        var allowed=new UnlockState(SaveManager.Instance.Progress).Characters
            .Where(c=>Short(c.Id.Entry)!=c.Id.Entry).ToList();
        if(allowed.Count==0) return;
        var box=new PanelContainer {Name=Panel};
        var slate=new StyleBoxFlat {BgColor = new Color("#11252dea"),BorderColor=new Color("#658c87")};
        slate.SetBorderWidthAll(2);
        slate.SetCornerRadiusAll(12);
        slate.SetContentMarginAll(12);
        box.AddThemeStyleboxOverride("panel",slate);
        var header=new HBoxContainer {Alignment=BoxContainer.AlignmentMode.Center};
        header.AddThemeConstantOverride("separation",14);
        box.AddChild(header);
        menu.AddChild(box);
        box.SetAnchorsPreset(Control.LayoutPreset.CenterTop);
        box.OffsetLeft=-375;box.OffsetRight=375;box.OffsetTop=28;box.OffsetBottom=114;
        var title=new Label{Text="本地组队",VerticalAlignment=VerticalAlignment.Center};
        title.AddThemeColorOverride("font_color",new Color("#f2dd99"));
        var who=new OptionButton{Name="TeamRole",CustomMinimumSize=new Vector2(190,48)};
        var pace=new OptionButton{Name="TeamPace",CustomMinimumSize=new Vector2(140,48)};
        var go=new Button{Name="TeamStart", Text="选我的角色  ›",CustomMinimumSize=new Vector2(154,48)};
        var face=menu.FindChildren("*","Label",true,false).OfType<Label>().FirstOrDefault()?.GetThemeFont("font");
        foreach(Control w in new Control[]{ title,who,pace,go })
        {
            header.AddChild(w);
            w.AddThemeFontSizeOverride("font_size",22);
            if(face!=null)w.AddThemeFontOverride("font",face);
            if(w is OptionButton pick)
            {
                if(face!=null)pick.GetPopup().AddThemeFontOverride("font",face);
                pick.GetPopup().AddThemeFontSizeOverride("font_size",22);
            }
        }
        foreach(var c in allowed) who.AddItem("AI  "+Short(c.Id.Entry));
        who.Select(Math.Max(0,allowed.FindIndex(c=>c.Id.Entry==LastRole)));
        foreach(string option in new[]{"看手牌配合","等我打完","同时出牌"})pace.AddItem(option);
        pace.Select((int)Pace);
        pace.TooltipText="看手牌配合会等待你的增伤牌，也能先给你挂增伤。对局内可切换。";
        go.Pressed+=()=>Entry.Guard(() => {
            if(menu._stack.Peek()!=menu || SaveManager.Instance.HasMultiplayerRunSave ||
                (uint)who.Selected>=(uint)allowed.Count) return;
            Pace=(Pacing)pace.Selected;
            LastRole=allowed[who.Selected].Id.Entry;
            Start(menu, allowed[who.Selected]);
        });
        Entry.Log("Setup choices="+string.Join(",",allowed.Select(x=>x.Id.Entry)));
    }
    private static void Start(NMultiplayerSubmenu menu, CharacterModel ai)
    {
        var wire=SeatLink.Create();
        var view=menu._stack.GetSubmenuType<NCharacterSelectScreen>();
        view.InitializeMultiplayerAsHost(wire.Service,SeatLink.Capacity);
        menu._stack.Push(view);
        AddSeat(view,wire,ai);
    }
    private static void AddSeat(NCharacterSelectScreen view,SeatLink wire,CharacterModel ai)
    {
        var lobby=view.Lobby;
        if (lobby==null || !wire.PrivateRoom || !ReferenceEquals(lobby.NetService,wire.Service) ||
            lobby.Players.Count is <1 or >=SeatLink.Capacity || lobby.LocalPlayer.id!=wire.NetId ||
            lobby.LocalPlayer.isReady || (lobby.Players.Count>1 && !OurRoom(lobby)))
            throw new InvalidOperationException("没有找到本地玩家");
        var index=lobby.Players.Count;
        var id=SeatLink.IdAt(index);
        BotRoles[index-1]=ai.Id.Entry;
        var seat=lobby.LocalPlayer;
        var added=GameApi.Add(lobby,seat,id) ?? throw new InvalidOperationException("AI 座位不可用");
        lobby.LobbyListener.PlayerConnected(added);
        SetRole(lobby,index,ai);
        Entry.Log($"Room S{index+1} {ai.Id.Entry} ready={lobby.Players[index].isReady} peers={wire.ConnectedPeerIds.Count()}");
    }
    private static void SetRole(StartRunLobby lobby,int index,CharacterModel ai)
    {
        if (!OurRoom(lobby) || lobby.LocalPlayer.isReady || index<1 || index>=lobby.Players.Count) return;
        var id=SeatLink.IdAt(index);
        BotRoles[index-1]=ai.Id.Entry;
        if(index==1)LastRole=ai.Id.Entry;
        lobby.ChangeCharacter(id,ai,false);
        for(int i=1;i<lobby.Players.Count;i++)
            if(!lobby.Players[i].isReady)
                lobby.HandlePlayerReadyMessage(new LobbyPlayerSetReadyMessage{ready=true},SeatLink.IdAt(i));
    }

    [HarmonyPatch(typeof(PlatformUtil),nameof(PlatformUtil.GetPlayerName))]
    private static class Name
    {
        static bool Prefix(ulong __1, ref string __result)
        {
            if (!SeatLink.IsBotId(__1)) return true;
            var view=NGame.Instance?.MainMenu?.SubmenuStack?.Peek();
            if(Entry.Connection is not {PrivateRoom:true} &&
               view is not NCharacterSelectScreen {Lobby.NetService:NetHostGameService {NetHost:SeatLink {PrivateRoom:true}}} &&
               view is not NMultiplayerLoadGameScreen {_runLobby.NetService:NetHostGameService {NetHost:SeatLink {PrivateRoom:true}}})
                return true;
            int i=(int)(__1-SeatLink.Companion);
            __result=$"AI {i+1} · {Short(BotRoles[i])}"; return false;
        }
    }

    [HarmonyPatch(typeof(NMultiplayerSubmenu),nameof(NMultiplayerSubmenu.StartHost))]
    private static class ContinuePair
    {
        static bool Prefix(NMultiplayerSubmenu __instance, SerializableRun __0)
        {
            if (!SeatLink.IsParty(__0,PlatformUtil.GetLocalPlayerId(PlatformUtil.PrimaryPlatform))) return true;
            Entry.Guard(() => {
                var local=SeatLink.Create();
                if (__0.Players[0].NetId!=local.NetId) throw new InvalidOperationException("存档角色不属于当前本地玩家");
                for(int i=1;i<__0.Players.Count;i++)BotRoles[i-1]=__0.Players[i].CharacterId?.Entry??"队友";
                LastRole=BotRoles[0];
                var picker=__instance._stack.GetSubmenuType<NMultiplayerLoadGameScreen>();
                picker.InitializeAsHost(local.Service,__0);
                __instance._stack.Push(picker);
            });
            return false;
        }
    }
    [HarmonyPatch(typeof(LoadRunLobby),nameof(LoadRunLobby.AddLocalHostPlayer))]
    private static class ReturnSeat
    {
        static void Postfix(LoadRunLobby __instance)
        {
            if (__instance.NetService is not NetHostGameService { NetHost:SeatLink {PrivateRoom:true} } ||
                !SeatLink.IsParty(__instance.Run,__instance.NetService.NetId) ||
                __instance.Players.Count!=1) return;
            for(int i=1;i<__instance.Run.Players.Count;i++)
            {
                var rejoin=new PlayerReconnectedMessage{ player=new LoadRunLobbyPlayer{
                    id=SeatLink.IdAt(i),isReady=true,isModded=true} };
                __instance.HandlePlayerReconnectedMessage(rejoin,__instance.NetService.NetId);
            }
            Entry.Log("Resume seats="+__instance.Players.Count);
        }
    }
}
