using System.Numerics;

sealed class Mapping
{
    public static readonly Vector2[] Goals = [
        new(.5f,.5f), new(.07f,.09f), new(.5f,.09f), new(.93f,.09f),
        new(.93f,.5f), new(.93f,.91f), new(.5f,.91f), new(.07f,.91f), new(.07f,.5f),
        new(.28f,.31f), new(.73f,.68f), new(.72f,.29f), new(.27f,.71f)
    ];
    readonly Vector2 center, a, b;
    public Mapping(List<Vector2> points)
    {
        center = points.Take(9).Aggregate(Vector2.Zero,(x,y)=>x+y)/9;
        float xx=0, xy=0, yy=0;
        Vector2 u=default,v=default;
        for(int i=0;i<9;i++) {
            var d=points[i]-center;
            xx+=d.X*d.X; xy+=d.X*d.Y; yy+=d.Y*d.Y;
            u+=d.X*(Goals[i]-new Vector2(.5f));
            v+=d.Y*(Goals[i]-new Vector2(.5f));
        }
        float det=xx*yy-xy*xy;
        if(det<1e-9f || det<.005f*xx*yy) throw new ArgumentException("Слишком мало движения глаз");
        a=(yy*u-xy*v)/det;
        b=(xx*v-xy*u)/det;
        if(Enumerable.Range(0,9).Average(i=>Vector2.Distance(Project(points[i]),Goals[i]))>.21)
            throw new ArgumentException("Взгляд нестабилен. Повторите калибровку");
    }
    public Vector2 Project(Vector2 point) => new Vector2(.5f)+a*(point.X-center.X)+b*(point.Y-center.Y);
    public static Vector2 Median(List<Vector2> samples) =>
        new(samples.Select(p=>p.X).Order().ElementAt(samples.Count/2),
            samples.Select(p=>p.Y).Order().ElementAt(samples.Count/2));
    public double Error(List<Vector2> points, Size size) =>
        Enumerable.Range(9,4).Average(i=>((Project(points[i])-Goals[i])*new Vector2(size.Width,size.Height)).Length());
}
