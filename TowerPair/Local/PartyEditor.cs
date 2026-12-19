using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Saves;

namespace TowerPair.Local;
internal static partial class PairMenu
{
    // Only attached to our private transport. A room with a real guest never gets these controls.
    private static void PartyEditor(NCharacterSelectScreen view, StartRunLobby lobby, PanelContainer pane,
        VBoxContainer rows, IReadOnlyList<CharacterModel> choices)
    {
        int size=lobby.Players.Count;
        bool Active()=>view.Lobby==lobby && view._stack.Peek()==view && !lobby.LocalPlayer.isReady &&
            lobby.Players.Count==size && OurRoom(lobby) && !SaveManager.Instance.HasMultiplayerRunSave;
        var face=new SystemFont{FontNames=new[]{"Microsoft YaHei UI","Microsoft YaHei","Noto Sans CJK SC","SimHei"}};
        var accent=new Color("#8cded0");
        T Put<T>(Control row,T child,int pts=18) where T:Control
        {
            row.AddChild(child);
            child.AddThemeFontOverride("font",face);
            child.AddThemeFontSizeOverride("font_size",pts);
            child.AddThemeColorOverride("font_color",new Color("#eff5f3"));
            return child;
        }
        HBoxContainer Row()
        {
            var row=new HBoxContainer();
            row.AddThemeConstantOverride("separation",5);
            rows.AddChild(row);
            return row;
        }
        var header=Row();
        var title=Put(header,new Label{Text="本地组队",SizeFlagsHorizontal=Control.SizeFlags.ExpandFill},17);
        title.AddThemeColorOverride("font_color",accent);
        Put(header,new Label{Text=$"你 + {size-1} 位 AI"},16);
        var sizes=Row();
        for(int n=2;n<=SeatLink.Capacity;n++)
        {
            int goal=n;
            var button=Put(sizes,new Button{Name="Party"+n,Text=n+" 人",Disabled=n==size,
                FocusMode=Control.FocusModeEnum.None,MouseDefaultCursorShape=Control.CursorShape.PointingHand,
                CustomMinimumSize=new Vector2(67,36),SizeFlagsHorizontal=Control.SizeFlags.ExpandFill,
                TooltipText=n==2?"双人专用模型":"沿用双人模型，可看全队。三、四人暂未专门训练。"});
            button.AddThemeColorOverride("font_disabled_color",new Color("#0b292b"));
            button.AddThemeStyleboxOverride("disabled",HomeStyle("#8adccc","#8adccc"));
            button.AddThemeStyleboxOverride("normal",HomeStyle("#243b46","#44616b"));
            button.AddThemeStyleboxOverride("hover",HomeStyle("#345663","#97dfd3"));
            button.Pressed+=()=>Entry.Guard(()=>
            {
                if(!Active() || goal==size || lobby.NetService is not NetHostGameService {NetHost:SeatLink link})return;
                // Always remove from the end. Other players keep their slot, class, ascension and seed.
                for(int i=size-1;i>=goal;i--)
                {
                    if(!OurRoom(lobby) || lobby.LocalPlayer.isReady)return;
                    lobby.HandlePlayerLeftMessage(new PlayerLeftMessage{playerId=SeatLink.IdAt(i)},link.NetId);
                }
                for(int i=size;i<goal;i++)
                {
                    var role=choices.FirstOrDefault(c=>c.Id.Entry==BotRoles[i-1])
                        ?? choices.FirstOrDefault(c=>!lobby.Players.Any(p=>p.character==c)) ?? choices[0];
                    AddSeat(view,link,role);
                }
                pane.Visible=false;
                Entry.Log($"Party size={lobby.Players.Count} ready={lobby.Players.Skip(1).All(p=>p.isReady)}");
            });
        }
        for(int i=1;i<size;i++)
        {
            int pos=i;
            var row=Row();
            var tag=Put(row,new Label{Text=$"{i+1}P",CustomMinimumSize=new Vector2(42,37),
                VerticalAlignment=VerticalAlignment.Center},17);
            tag.AddThemeColorOverride("font_color",accent);
            var choose=Put(row,new OptionButton{Name=i==1?"AddRole":"AddRole"+(i+1),
                CustomMinimumSize=new Vector2(164,37),SizeFlagsHorizontal=Control.SizeFlags.ExpandFill,
                TooltipText=$"直接选第 {i+1} 位角色，可以和队友同职业。"});
            choose.GetPopup().AddThemeFontOverride("font",face);
            choose.GetPopup().AddThemeFontSizeOverride("font_size",19);
            for(int j=0;j<choices.Count;j++)
            {
                choose.AddItem(Short(choices[j].Id.Entry));
                if(choices[j].Id==lobby.Players[i].character.Id)choose.Select(j);
            }
            choose.ItemSelected+=index=>Entry.Guard(()=>
            {
                if(!Active() || index<0 || index>=choices.Count)return;
                SetRole(lobby,pos,choices[(int)index]);
                Entry.Log($"Change companion S{pos+1} {lobby.Players[pos].character.Id.Entry}");
            });
        }
#if BUNDLED_MODEL
        var field=Row();
        Put(field,new Label{Text="种子",CustomMinimumSize=new Vector2(42,36),
            VerticalAlignment=VerticalAlignment.Center},17);
        var seed=Put(field,new LineEdit{Name="PairSeed",PlaceholderText="留空随机",Text=lobby.Seed??"",
            CustomMinimumSize=new Vector2(164,36),SizeFlagsHorizontal=Control.SizeFlags.ExpandFill,
            MaxLength=32,ClearButtonEnabled=true,TooltipText="只影响这一次本地开局。"},16);
        seed.TextChanged+=text=>
        {
            if(Active())lobby.Seed=string.IsNullOrWhiteSpace(text)?null:SeedHelper.CanonicalizeSeed(text);
        };
        seed.TextSubmitted+=_=>seed.ReleaseFocus();
        {
            var hint=Put(rows,new Label{Text=size>2?"试用中 · 沿用双人模型":"3 人和 4 人为试用",HorizontalAlignment=HorizontalAlignment.Center},15);
            hint.AddThemeColorOverride("font_color",new Color(size>2?"#edcf91":"#adc1cc"));
        }
#endif
        view.AddChild(pane);
        pane.Position=new Vector2(18,304);
        pane.Visible=!lobby.LocalPlayer.isReady;
        Entry.Log($"Party editor {size} {pane.GetGlobalRect()}");
    }
}
