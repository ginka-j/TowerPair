using System;
using System.Collections.Generic;
namespace TowerPair.Inference;
internal static partial class MathOps
{
    internal static T Forward(string network,Dictionary<string,T> b,T[] w)=>network switch
    {
        "6d88701d3a83"=>Network_6d88701d3a83(b,w),
        "85e7080bfde1"=>Network_85e7080bfde1(b,w),
        "af525e577299"=>Network_af525e577299(b,w),
        "c1e9a11784d5"=>Network_c1e9a11784d5(b,w),
        "d9463364e838"=>Network_d9463364e838(b,w),
        _=>throw new ArgumentOutOfRangeException(nameof(network))
    };
}
