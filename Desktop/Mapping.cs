using System.Numerics;
using System.IO;
using System.Text.Json;

record Plan(Vector2[] Goals,int Train,int Duration)
{
    public static readonly Plan Basic=new([
        new(.5f,.5f), new(.07f,.09f), new(.5f,.09f), new(.93f,.09f),
        new(.93f,.5f), new(.93f,.91f), new(.5f,.91f), new(.07f,.91f), new(.07f,.5f),
        new(.28f,.31f), new(.73f,.68f), new(.72f,.29f), new(.27f,.71f)
    ],9,3500);
    public static readonly Plan Full=new([
        ..from row in Enumerable.Range(0,5)
          from col in Enumerable.Range(0,5)
          select new Vector2(.06f+.22f*(row%2==0?col:4-col),.08f+.21f*row),
        new(.18f,.19f),new(.80f,.82f),new(.84f,.22f),
        new(.16f,.76f),new(.61f,.39f),new(.38f,.63f)
    ],25,5000);
}

// Normalize each input axis before solving the regularized least squares system.
record Mapping(double[] Coefficients)
{
    static void Features(double x,double y,Span<double> f) {
        f[0]=1; f[1]=x; f[2]=y;
        if(f.Length==6){f[3]=x*x;f[4]=x*y;f[5]=y*y;}
    }
    public Vector2 Project(Vector2 p) {
        var c=Coefficients;
        int n=(c.Length-4)/2;
        Span<double> f=stackalloc double[n];
        Features((p.X-c[0])/c[2],(p.Y-c[1])/c[3],f);
        double x=0,y=0;
        for(int i=0;i<n;i++){x+=c[4+i]*f[i];y+=c[4+n+i]*f[i];}
        return new((float)x,(float)y);
    }
    public bool Valid=>Coefficients is {Length:10 or 16} c && c.All(double.IsFinite) && c[2]>0 && c[3]>0;
    public static Mapping Fit(List<Vector2> samples,Plan plan,bool curved=false) {
        int count=plan.Train,n=curved?6:3;
        var points=samples.Take(count).ToArray();
        var c=new double[4+n*2];
        c[0]=points.Average(p=>(double)p.X); c[1]=points.Average(p=>(double)p.Y);
        c[2]=Math.Sqrt(points.Average(p=>Math.Pow(p.X-c[0],2)));
        c[3]=Math.Sqrt(points.Average(p=>Math.Pow(p.Y-c[1],2)));
        var bad=new ArgumentException("Недостаточно движения глаз. Повторите калибровку.");
        if(c[2]<.001 || c[3]<.001)throw bad;
        var matrix=new double[n,n+2];
        var f=new double[n];
        for(int k=0;k<count;k++){
            Features((points[k].X-c[0])/c[2],(points[k].Y-c[1])/c[3],f);
            for(int i=0;i<n;i++){
                for(int j=0;j<n;j++)matrix[i,j]+=f[i]*f[j];
                matrix[i,n]+=f[i]*plan.Goals[k].X;
                matrix[i,n+1]+=f[i]*plan.Goals[k].Y;
            }
        }
        if(Math.Abs(matrix[1,2])>.997*count)throw bad;
        for(int i=3;i<n;i++)matrix[i,i]+=.35;
        for(int i=0;i<n;i++){
            double pivot=matrix[i,i];
            if(Math.Abs(pivot)<1e-8)throw bad;
            for(int j=i;j<n+2;j++)matrix[i,j]/=pivot;
            for(int k=0;k<n;k++){
                if(k==i)continue;
                double scale=matrix[k,i];
                for(int j=i;j<n+2;j++)matrix[k,j]-=matrix[i,j]*scale;
            }
        }
        for(int i=0;i<n;i++){c[4+i]=matrix[i,n];c[4+n+i]=matrix[i,n+1];}
        var fit=new Mapping(c);
        if(!fit.Valid || Enumerable.Range(0,count).Average(i=>Vector2.Distance(fit.Project(points[i]),plan.Goals[i]))>.21)
            throw new ArgumentException("Взгляд нестабилен. Попробуйте ещё раз.");
        return fit;
    }
    public static Vector2 Median(List<Vector2> samples) =>
        new(samples.Select(p=>p.X).Order().ElementAt(samples.Count/2),
            samples.Select(p=>p.Y).Order().ElementAt(samples.Count/2));
    public double Error(List<Vector2> points,Size size,Plan plan) =>
        Enumerable.Range(plan.Train,plan.Goals.Length-plan.Train)
            .Average(i=>(double)((Project(points[i])-plan.Goals[i])*new Vector2(size.Width,size.Height)).Length());

    public static (Mapping Model,double Error) Choose(List<Vector2> points,Size size,Plan plan,Mapping? prior) {
        var best=Fit(points,plan);
        double error=best.Error(points,size,plan);
        if(plan==Plan.Full) {
            var curved=Fit(points,plan,true);
            double nonlinear=curved.Error(points,size,plan);
            if(nonlinear<error*.95){best=curved;error=nonlinear;}
            if(prior!=null && prior.Error(points,size,plan) is double previous && previous<=error) {
                best=prior;error=previous;
            }
        }
        if(!double.IsFinite(error)||error>Math.Min(size.Width,size.Height)*.25)
            throw new ArgumentException($"Ошибка {error:F0} пикс. Поправьте камеру и повторите.");
        return (best,error);
    }
}

record Profile(Mapping Model,double Error,bool Full);
sealed class Profiles(string path)
{
    readonly Dictionary<string,Profile> data=Load(path);
    static Dictionary<string,Profile> Load(string path){
        try{
            var saved=JsonSerializer.Deserialize<Dictionary<string,Profile>>(File.ReadAllText(path));
            return saved?.Where(k=>k.Value?.Model?.Valid==true && double.IsFinite(k.Value.Error))
                .ToDictionary()??new();
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){return new();}
    }
    public Profile? Get(string key)=>data.GetValueOrDefault(key);
    public bool Save(string key,Profile profile){
        data[key]=profile;
        try{
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path+".tmp",JsonSerializer.Serialize(data));
            File.Move(path+".tmp",path,true);
            return true;
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
    }
}
