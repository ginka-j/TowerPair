using System;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Nodes;
namespace TowerPair.Local;

internal sealed partial class PairSession
{
    private CanvasLayer? overlay;
    private PanelContainer pane=null!;
    private VBoxContainer details=null!;
    private Label label=null!,tipText=null!,botText=null!,tipLabel=null!;
    private Button pilotButton=null!,fold=null!,mode=null!,hold=null!,hints=null!;
    private Font face=null!;
    private bool collapsed,dragging;
    private bool? pilotStyle;
    private Vector2 drag,screen;
    private static Vector2? savedPosition;
    private int keys;
    private static string Plain(string text)
    {
        if(text.IndexOf('[')<0)return text;
        return System.Text.RegularExpressions.Regex.Replace(text,@"\[[^\]]{1,60}\]","");
    }
    private static StyleBoxFlat Background(string color,string edge,int rounding,int pad)
    {
        var style=new StyleBoxFlat{BgColor=new Color(color),BorderColor=new Color(edge)};
        style.SetCornerRadiusAll(rounding);style.SetBorderWidthAll(1);style.SetContentMarginAll(pad);
        return style;
    }
    private T Add<T>(Node parent,T node,int size,string color) where T:Control
    {
        parent.AddChild(node);
        node.AddThemeFontOverride("font",face);
        node.AddThemeFontSizeOverride("font_size",size);
        node.AddThemeColorOverride("font_color",new Color(color));
        return node;
    }
    private Button Tap(Node parent,string id,string hint,Action callback,int width=90)
    {
        var b=Add(parent,new Button{Name=id,TooltipText=hint,FocusMode=Control.FocusModeEnum.None,
            CustomMinimumSize=new Vector2(width,32),MouseDefaultCursorShape=Control.CursorShape.PointingHand},16,"#dce7e3");
        b.AddThemeStyleboxOverride("normal",Background("#223641","#405763",6,4));
        b.AddThemeStyleboxOverride("hover",Background("#365561","#72c7b5",6,4));
        b.AddThemeStyleboxOverride("pressed",Background("#162931","#edcc83",6,4));
        b.Pressed+=()=>Entry.Guard(callback);
        return b;
    }
    private Label Line(string id,string tag,string color)
    {
        var row=new HBoxContainer();details.AddChild(row);
        row.AddThemeConstantOverride("separation",8);
        var title=Add(row,new Label{Text=tag,CustomMinimumSize=new Vector2(52,30),VerticalAlignment=VerticalAlignment.Center},17,color);
        if(id=="Tip")tipLabel=title;
        return Add(row,new Label{Name=id,CustomMinimumSize=new Vector2(277,30),
            SizeFlagsHorizontal=Control.SizeFlags.ExpandFill,AutowrapMode=TextServer.AutowrapMode.WordSmart,
            VerticalAlignment=VerticalAlignment.Center},19,"#f4f5ed");
    }
    private void ShowLine(Label line,string value)
    {
        // Keep controls stationary during combat; let exceptional long titles grow.
        var min=new Vector2(277,Fight.IsInProgress?56:30);
        if(line.CustomMinimumSize!=min)line.CustomMinimumSize=min;
        int split=value.Contains('\n')?-1:value.IndexOf(" → ",StringComparison.Ordinal);
        string shown=split>0 ? value[..split]+"\n"+value[(split+1)..] : value;
        if(line.Text==shown)return;
        line.Text=shown;line.TooltipText=value;
    }
    private void CreateHud()
    {
        var tree=NGame.Instance!.GetTree();
        overlay=new CanvasLayer {Name="TowerPairHud",Layer=70};
        tree.Root.AddChild(overlay);
        face=new SystemFont{FontNames=new[]{"Microsoft YaHei UI","Microsoft YaHei","Noto Sans CJK SC","SimHei"},FontWeight=500};
        pane=new PanelContainer{Name="Duo",MouseFilter=Control.MouseFilterEnum.Pass};
        pane.AddThemeStyleboxOverride("panel",Background("#101e29f1","#56717b",11,11));
        overlay.AddChild(pane);
        var stack=new VBoxContainer();pane.AddChild(stack);
        var top=new HBoxContainer();stack.AddChild(top);
        label=Add(top,new Label{Name="Grip",CustomMinimumSize=new Vector2(158,31),
            SizeFlagsHorizontal=Control.SizeFlags.ExpandFill,MouseFilter=Control.MouseFilterEnum.Stop,
            TooltipText="按住这里拖动",MouseDefaultCursorShape=Control.CursorShape.Drag,
            VerticalAlignment=VerticalAlignment.Center},16,"#f4d28b");
        label.GuiInput+=e=>{
            if(e is InputEventMouseButton {ButtonIndex:MouseButton.Left} click)
            {
                dragging=click.Pressed;
                drag=pane.GetGlobalMousePosition()-pane.Position;
            }
            if(dragging && e is InputEventMouseMotion)
            {
                savedPosition=pane.GetGlobalMousePosition()-drag;
                Place();
            }
        };
        pilotButton=Tap(top,"Auto","替我操作自己的角色，点「我来操作」随时接手",()=>SetPilot(!pilot),96);
        fold=Tap(top,"Fold","F8 收起或展开",Fold,56);
        details=new VBoxContainer();stack.AddChild(details);
        details.AddThemeConstantOverride("separation",4);
        tipText=Line("Tip","建议","#81e2cc");
        botText=Line("Partner","队友","#a2c3ff");
        var controls=new HBoxContainer{Alignment=BoxContainer.AlignmentMode.Center};
        details.AddChild(controls);controls.AddThemeConstantOverride("separation",7);
        mode=Tap(controls,"Pace","F9 配合、等你打完、同时出牌",Cycle,121);
        hold=Tap(controls,"Pause","F10 暂停或继续队友的下一步，已打出的牌会结算",Pause,109);
        hints=Tap(controls,"Hints","只切换文字和指示，不改变操作权",Hints,92);
        pane.Resized+=Place;
        Place();
        Entry.Log("HUD created "+screen+" han="+face.HasChar('建'));
    }
    private void Place()
    {
        screen=pane.GetViewportRect().Size;
        var end=(screen-pane.Size-Vector2.One*10).Max(Vector2.One*10);
        var p=savedPosition??new Vector2(end.X-16,Math.Min(162,screen.Y*.17f));
        pane.Position=p.Clamp(Vector2.One*10,end);
    }
    private void Fold()
    {
        collapsed=!collapsed;details.Visible=!collapsed;
        pane.ResetSize();Place();Entry.Log("HUD folded="+collapsed);
    }
    private void Cycle()
    {
        if(pilot || !HasBot)return;
        PairMenu.Pace=(Pacing)(((int)PairMenu.Pace+1)%3);
        InvalidateParty();Entry.Log("HUD pace "+PairMenu.Pace);
    }
    private void Pause()
    {
        if(!HasBot && !pilot)return;
        paused=!paused;InvalidateParty();Entry.Log("HUD pause="+paused);
    }
    private void Hints()
    {
        quiet=!quiet;ClearTip(quiet?"已关闭":"计算中…");Entry.Log("HUD quiet="+quiet);
    }
    private void RenderHud()
    {
        if(overlay==null)CreateHud();
        int mask=(Input.IsKeyPressed(Key.F8)?1:0)|(Input.IsKeyPressed(Key.F9)?2:0)|(Input.IsKeyPressed(Key.F10)?4:0);
        int down=mask&~keys;keys=mask;
        if((down&1)!=0)Fold();
        if((down&2)!=0)Cycle();
        if((down&4)!=0)Pause();
        if(screen!=pane.GetViewportRect().Size)Place();
        string engine=paused?"已暂停":pilot?(HasBot?$"{count} 人自动":"代我操作"):actor.Status;
        pilotButton.Text=pilot?"我来操作":"全自动";
        if(pilotStyle!=pilot)
        {
            pilotStyle=pilot;
            pilotButton.AddThemeColorOverride("font_color",new Color(pilot?"#ffda82":"#a4f2dd"));
            pilotButton.AddThemeStyleboxOverride("normal",pilot?Background("#493522","#c18b46",6,4):Background("#174239","#427d72",6,4));
        }
        string title=HasBot?(count==2?PairMenu.Short(Right.Character.Id.Entry):$"{count} 人试用"):$"{count} 人联机";
        label.Text=title+"  ·  "+engine;
        fold.Text=collapsed?"展开":"收起";
        PointerTick();
        if(collapsed)return;
        tipLabel.Text=pilot?"代打":"建议";
        tipLabel.TooltipText=pilot?"AI 正在操作你的角色":"只给建议，你自己操作";
        ShowLine(tipText,Plain(noticeUntil>Time.GetTicksMsec()?notice:quiet?"建议已关":suggestion));
        string ActionText(PairSession s)=>Plain(paused?"等待继续":s.nextPlay!=""?s.nextPlay:s.status);
        ShowLine(botText,!HasBot?"只操作你自己的角色":count==2?ActionText(this):
            string.Join("\n",Team.Select(s=>$"{s.PartnerSeat+1}P {PairMenu.Short(s.Right.Character.Id.Entry)} · {ActionText(s)}")));
        if(pane.Size!=pane.GetCombinedMinimumSize())pane.ResetSize();
        mode.Visible=HasBot;
        mode.Disabled=pilot || !HasBot;
        hold.Visible=HasBot || pilot;
        mode.TooltipText=pilot?"正在托管，按座位轮流出手。点「我来操作」恢复原来的节奏。":PairMenu.Pace switch{
            Pacing.Wait=>"等你按结束回合，队友再出牌",Pacing.Quick=>"队友有牌就打，不等你先出",_=>"你能先挂易伤时，队友会等你"
        };
        mode.Text=pilot?"自动协调":PairMenu.Pace switch{Pacing.Quick=>"同时出牌  F9",Pacing.Wait=>"等我打完  F9",_=>"看牌配合  F9"};
        hold.TooltipText=!HasBot?"只暂停你的托管":pilot?"暂停全队，已提交的动作会结算":"暂停队友，已提交的动作会结算";
        hold.Text=paused?"继续  F10":"暂停  F10";
        hints.Text=quiet?"开建议":"关建议";
    }
}
