using System;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using SpireHost.Driver;
namespace TowerPair.Local;

internal sealed partial class PairSession
{
    private bool RouteHint()
    {
        if(NMapScreen.Instance is not {IsOpen:true,IsTravelEnabled:true,IsTraveling:false})return false;
        var sync=Manager.MapSelectionSynchronizer;
        var map=Run.Map;
        if(sync==null || map==null)return false;
        if(sync.GetVote(Left)!=null){ClearTip("已选路线");return true;}
        var ctx=new MapContext{Map=map};
        var nodes=ctx.Travelable;
        var visited=Run.VisitedMapCoords;
        if(visited.Count==0)nodes.Add(map.StartingMapPoint);
        else
        {
            var last=visited[^1];
            if(last==map.BossMapPoint.coord && map.SecondBossMapPoint!=null)nodes.Add(map.SecondBossMapPoint);
            else if(last.row==map.GetRowCount()-1)nodes.Add(map.BossMapPoint);
            else if(map.GetPoint(last) is {} current)
                nodes.AddRange(MapTravel.GetTravelablePointsFrom(Run,current));
        }
        if(nodes.Count==0)return false;
        nodes.Sort((a,b)=>a.coord.row==b.coord.row?a.coord.col.CompareTo(b.coord.col):a.coord.row.CompareTo(b.coord.row));
        foreach(var player in Run.Players)
            ctx.SeatVotes.Add(sync.GetVote(player) is {} v && v.mapGenerationCount==sync.MapGenerationCount?map.GetPoint(v.coord):null);
        var d=new Decision(DecisionKind.Map,null,LocalSeat,context:ctx);
        foreach(var node in nodes)d.Add(Verb.Travel,LocalSeat,GameRef.OfMapPoint(node));
        Advise(d);return true;
    }
    private static string RoadLabel(Decision d,MapPoint node,int index)
    {
        string direction=d.Actions.Count switch
        {
            1=>"",_ when index==0=>"左路 · ",_ when index==d.Actions.Count-1=>"右路 · ",
            3=>"中路 · ",_=>$"从左第 {index+1} 条 · "
        };
        return direction+(node.PointType switch
        {
            MapPointType.Unknown=>"问号",MapPointType.RestSite=>"火堆",MapPointType.Elite=>"精英",
            MapPointType.Shop=>"商店",MapPointType.Treasure=>"宝箱",MapPointType.Boss=>"首领",
            MapPointType.Ancient=>"远古之民",MapPointType.Monster=>"小怪",_=>"继续"
        });
    }
}
