using System.Globalization;
namespace Y2Kable;
public readonly record struct ScreenFitVideoGeometry(string AspectRatio,string CropGeometry)
{
    public static double AspectScale(ScreenFitOptions options,bool active)
    {
        if(!active)return 1;
        var value=options.Normalize();
        return (100d-value.Left!.Value-value.Right!.Value)/(100d-value.Top!.Value-value.Bottom!.Value);
    }
    public static ScreenFitVideoGeometry Calculate(ScreenFitOptions options,bool active,double sourceAspect,bool cropTo43,uint sourceWidth=0,uint sourceHeight=0)
    {
        var scale=AspectScale(options,active);
        if(Math.Abs(scale-1)<0.000001 || !double.IsFinite(sourceAspect) || sourceAspect<=0)
            return new("",cropTo43?"4:3":"");
        // Apply the same independent X/Y transform to the original display aspect
        // and crop ratio. Existing letterboxing and the chosen 4:3 source crop stay
        // intact; changing one edge does not add compensation bars on other edges.
        return new(Ratio(sourceAspect*scale,sourceWidth,sourceHeight),cropTo43?Ratio(4d/3*scale):"");
    }
    private static string Ratio(double aspect,uint width=0,uint height=0)
    {
        // VLC 3 uses 32-bit products when converting DAR to SAR and in the
        // denominators of vout_display_PlacePicture. Million-based decimal
        // ratios can overflow there even for 1080p, stretching the rendered
        // picture although AspectRatio reports the requested value correctly.
        // Prefer a small rational, checking the resulting SAR against the
        // actual source dimensions. Common TV ratios/margins remain exact.
        uint bestNum=1,bestDen=1;
        double bestError=double.MaxValue;
        for(uint den=1;den<=1000;den++)
        {
            double rounded=Math.Round(aspect*den);
            if(rounded<1 || rounded>10000)continue;
            uint num=(uint)rounded;
            if(width>0 && height>0)
            {
                ulong sarNum=(ulong)num*height,sarDen=(ulong)den*width;
                if(sarNum>uint.MaxValue || sarDen>uint.MaxValue)continue;
                ulong divisor=Gcd(sarNum,sarDen);
                if((ulong)width*(sarNum/divisor)>int.MaxValue ||
                   (ulong)height*(sarDen/divisor)>int.MaxValue)continue;
            }
            double error=Math.Abs((double)num/den-aspect);
            if(error>=bestError)continue;
            bestNum=num;bestDen=den;bestError=error;
            if(error<1e-10)break;
        }
        return bestNum.ToString(CultureInfo.InvariantCulture)+":"+bestDen.ToString(CultureInfo.InvariantCulture);
    }
    private static ulong Gcd(ulong a,ulong b)
    {
        while(b!=0){var remainder=a%b;a=b;b=remainder;}
        return a;
    }
}
