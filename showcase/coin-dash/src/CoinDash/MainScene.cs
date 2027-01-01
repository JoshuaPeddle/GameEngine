using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;
using SkiaSharp;

namespace CoinDash;

public partial class MainScene : Scene
{
    public override int VirtualWidth => 960;
    public override int VirtualHeight => 540;
    public int Stage { get; private set; }
    public int Coins { get; private set; }
    public int Total => coins.Count;
    public double X => Math.Round(px, 2);
    public double Y => Math.Round(py, 2);
    public int Platform => ground;
    public int Falls { get; private set; }
    public double Seconds => Math.Round(elapsed, 2);
    public string Mode => won ? "Complete" : paused ? "Paused" : intro ? "Ready" : "Running";
    public double Target => coins.Where(c => !c.Taken).OrderBy(c => Math.Abs(px-c.X)).FirstOrDefault()?.X ?? exit;

    record Ledge(int X, int Y, int Width, int Count, int Lift = 0)
    {
        public double Top(double t) => Y + Lift * Math.Sin(t * 2 + X);
    }

    static readonly Ledge[][] routes = {
        new Ledge[] {
            new(0,214,154,3), new(185,174,84,3), new(308,134,82,3), new(426,181,88,2),
            new(566,212,105,3), new(719,167,70,2), new(840,126,78,2), new(975,163,66,2),
            new(1094,204,90,2), new(1242,158,166,2) },
        new Ledge[] {
            new(0,210,120,2), new(178,165,76,2), new(315,127,72,2), new(452,166,74,2,13),
            new(601,202,83,3), new(749,154,70,2), new(880,116,62,2), new(1020,152,68,2,-14),
            new(1155,194,79,2), new(1305,147,90,3), new(1460,107,160,2) },
        new Ledge[] {
            new(0,211,120,2), new(194,170,64,2,14), new(330,134,66,2), new(478,175,60,2),
            new(620,207,62,2,-16), new(755,163,60,2), new(892,115,68,2), new(1045,151,62,2,15),
            new(1189,192,59,2), new(1328,148,64,2), new(1466,119,61,2,-19), new(1611,168,162,2) }
    };
    class Token(int x, int ledge)
    {
        public int X = x, Ledge = ledge;
        public bool Taken;
    }
    readonly List<Token> coins = new();
    readonly List<(double x,double y,double vx,double vy,double time,uint color)> sparks = new();
    readonly Random rng = new(4);
    Ledge[] route = null!;
    double px, py, vx, vy, cam, time, elapsed, buffer, grace, run, dunk, squash, winTime;
    int ground, safe, facing, exit;
    bool awaitRelease, intro, paused, won, touch, left, right, restart, pauseKey, jump;
    readonly Dictionary<long,(int direction,double y)> pad = new();
    SKBitmap screen = null!;
    Animation display = null!;

    public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> resetScene)
    {
        Engine!.RenderOptions.DrawFps = false;
        LoadAssets();
        screen = new SKBitmap(960,540,SKColorType.Bgra8888,SKAlphaType.Opaque);
        display = new Animation(screen,1,0);
        entities.CreateEntity("screen").With(new CTransform(new Vec2(480,270))).With(new CAnimation(display));
        input.MapKeys("left",GeKeys.A,GeKeys.Left);
        input.MapKeys("right",GeKeys.D,GeKeys.Right);
        input.MapKeys("jump",GeKeys.W,GeKeys.Up,GeKeys.Space);
        input.BindAction("left",b=>left=b);
        input.BindAction("right",b=>right=b);
        input.OnPressed("jump",()=>jump=true);
        input.OnPressed(GeKeys.R,()=>restart=true);
        input.OnPressed(GeKeys.P,()=>pauseKey=true);
        input.ReleaseGesturesEnabled = false;
        input.BindPointerAction(Pointer.PointerEventType.Press,p=>{
            double x=p.Position.X/2, y=p.Position.Y/2;
            touch=true;
            if(won){ jump=true; return; }
            if(paused && x>175 && x<305 && y>=143 && y<=162){ restart=true; return; }
            if(paused || (x>=440 && y<42)){ pauseKey=true; return; }
            if(x>=150) jump=true;
            else pad[p.ContactId]=(x<75?-1:1,y);
        });
        input.BindPointerAction(Pointer.PointerEventType.Move,p=>{
            if(!pad.TryGetValue(p.ContactId,out var held))return;
            if(p.Position.Y/2<held.y-15){
                jump=true;
                pad[p.ContactId]=(held.direction,-999);
            }
        });
        input.BindPointerAction(Pointer.PointerEventType.Release,p=>pad.Remove(p.ContactId));
        input.BindPointerAction(Pointer.PointerEventType.Cancel,p=>pad.Remove(p.ContactId));
        Start(1);
        Paint();
    }

    public override void Unload() => display.Dispose();

    void Start(int n)
    {
        if(n==1){ elapsed=0; Falls=0; }
        Stage=n;
        awaitRelease=n>1;
        route=routes[n-1];
        exit=route[^1].X+route[^1].Width-39;
        px=47; py=route[0].Y;
        safe=ground=0; facing=1;
        cam=vx=vy=dunk=run=squash=buffer=grace=winTime=0;
        intro=true; won=paused=false;
        sparks.Clear();
        coins.Clear(); Coins=0;
        for(int i=0;i<route.Length;i++){
            var l=route[i];
            int mid=i==0?l.Width-42:i==route.Length-1?40:l.Width/2;
            for(int k=0;k<l.Count;k++)
                coins.Add(new(l.X+mid+12*(2*k-l.Count+1),i));
        }
    }

    void Sound(string sound) => Audio?.Play(sound,SoundType.SoundEffect);
    void Burst(double x,double y,uint color,int count)
    {
        for(int i=0;i<count;i++)
            sparks.Add((x,y,rng.Next(-64,65),rng.Next(-100,-15),rng.Next(17,50)*.01,i%3==0?0xffffdf:color));
    }

    public override void Update(EntityManager entities,SystemContainer systems,double deltaSeconds)
    {
        if(restart){ Start(1); pad.Clear(); }
        else if(won){
            if(jump && winTime>.35)Start(1);
        } else if(pauseKey){ paused=!paused; pad.Clear(); }
        else if(!paused && jump)buffer=.14;
        if(paused && pauseKey) Paint();
        jump=restart=pauseKey=false;
        if(paused)return;
        int dir=(right||pad.Values.Any(v=>v.direction>0)?1:0)-(left||pad.Values.Any(v=>v.direction<0)?1:0);
        double dt=Math.Min(deltaSeconds,.1);
        int steps=Math.Max(1,(int)Math.Ceiling(dt*120));
        for(int k=0;k<steps;k++) Tick(dt/steps,dir);
        Paint();
    }

    void Tick(double dt,int dir)
    {
        time+=dt;
        for(int i=sparks.Count-1;i>=0;i--){
            var s=sparks[i];
            if(s.time<=dt){ sparks.RemoveAt(i);continue; }
            sparks[i]=(s.x+s.vx*dt,s.y+s.vy*dt,s.vx,s.vy+225*dt,s.time-dt,s.color);
        }
        if(won){ winTime+=dt;return; }
        if(awaitRelease){
            if(dir!=0){ buffer=0; return; }
            awaitRelease=false;
        }
        if(intro && dir==0 && buffer<=0)return;
        intro=false;
        elapsed+=dt;
        squash=Math.Max(0,squash-dt);
        if(dunk>0){
            dunk-=dt;
            if(dunk<=0){
                px=route[safe].X+route[safe].Width/2;
                py=route[safe].Top(time);
                vx=vy=buffer=0; ground=safe;
                Burst(px,py-10,0x85fff1,12);
            }
            return;
        }
        if(dir!=0)facing=dir;
        double accel=(dir==0?1400:1090)*dt;
        vx+=Math.Clamp(dir*126-vx,-accel,accel);
        if(ground>=0){
            grace=.105;
            py=route[ground].Top(time);
            run+=Math.Abs(vx)*dt;
        } else grace-=dt;
        if(grace>0 && buffer>0){
            ground=-1; buffer=grace=0; vy=-250;
            Sound("Leap"); Burst(px,py,0xc5ffdf,6);
        }
        buffer-=dt;
        px=Math.Clamp(px+vx*dt,8,exit+28);
        if(ground>=0 && (px<route[ground].X-4 || px>route[ground].X+route[ground].Width+4))
            ground=-1;
        if(ground<0){
            double prev=py;
            vy+=440*dt; py+=vy*dt;
            for(int i=0;i<route.Length;i++){
                var l=route[i];
                if(px<l.X-4 || px>l.X+l.Width+4 || prev>l.Top(time-dt)+.01 || py<l.Top(time)) continue;
                py=l.Top(time); vy=0; safe=ground=i; squash=.085;
                Burst(px,py,0x95ffde,4); break;
            }
        }
        cam=Math.Clamp(cam,Math.Clamp(px-212,0,exit-441),Math.Min(exit-441,Math.Max(0,px-148)));
        if(py>267){
            dunk=.32; Falls++; Sound("Splash"); Burst(px,251,0x7ddcff,20);return;
        }
        foreach(var c in coins){
            double y=route[c.Ledge].Top(time)-22;
            if(c.Taken || Math.Abs(px-c.X)>14 || py<y-8 || py>y+32)continue;
            c.Taken=true; Coins++; Burst(c.X,y,0xffbd28,12);
            Sound(Coins==Total?"Open":"Ping");
        }
        if(Coins==Total && Math.Abs(px-exit)<15 && ground==route.Length-1){
            Sound("Warp");
            if(Stage==3){won=true; Burst(px,py-25,0xffda32,50);}
            else Start(Stage+1);
        }
    }
}