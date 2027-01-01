using System.Runtime.InteropServices;
using static System.Math;

namespace CoinDash;
public partial class MainScene
{
    const uint Ink=0x211934, White=0xfffce0, Gold=0xffd541;
    readonly uint[] pixels=new uint[480*270];
    int scroll;

    void Box(int x,int y,int w,int h,uint color){
        int a=Max(x,0), b=Min(x+w,480);
        if(a>=b)return;
        for(int j=Max(0,y);j<Min(y+h,270);j++)
            pixels.AsSpan(480*j+a,b-a).Fill(color|0xff000000);
    }
    void Oval(int x,int y,int w,int h,uint c){
        for(int i=-h;i<=h;i++){
            int r=(int)(w*Sqrt(1-i*i/((h+.25)*(h+.25)))+.42);
            Box(x-r,y+i,2*r+1,1,c);
        }
    }
    static int Hash(int x,int seed=0){
        uint z=unchecked((uint)(x+seed*3281)*2654435761u);
        z=(z^(z>>16))*2246822519u;
        return (int)((z^(z>>13))&0x7fffffff);
    }
    static uint Mix(uint a,uint b,double f){
        f=Clamp(f,0,1); uint result=0;
        for(int i=0;i<24;i+=8)result|=(uint)(((a>>i)&255)*(1-f)+((b>>i)&255)*f)<<i;
        return result;
    }
    void Star(int x,int y,int size,uint color){
        Box(x-size+1,y,size*2-1,1,color); Box(x,y-size,1,size*2+1,color);
        if(size>=4)Box(x-1,y-1,3,3,color);
    }
    void Panel(int x,int y,int w,int h,uint fill=Ink){
        Box(x+3,y,w-6,h+2,Ink); Box(x+1,y+1,w-2,h,Ink); Box(x,y+3,w,h-4,Ink);
        Box(x+2,y+3,w-4,h-6,fill); Box(x+4,y+1,w-8,h-2,fill);
        Box(x+4,y+1,w-8,1,0x635879);
    }
    static readonly Dictionary<char,string> letters=new(){
        ['A']="699f99",['B']="e9e99e",['C']="798897",['D']="e9999e",['E']="f8e88f",['F']="f8e888",
        ['G']="788b97",['H']="99f999",['I']="e4444e",['J']="711196",['K']="9aca99",['L']="88888f",
        ['M']="9ff999",['N']="9ddbb9",['O']="699996",['P']="e99e88",['Q']="6999b7",['R']="e99ea9",
        ['S']="78e117",['T']="e44444",['U']="999996",['V']="999966",['W']="999ff9",['X']="996699",
        ['Y']="996444",['Z']="f1248f",['0']="699996",['1']="4c444e",['2']="e1168f",['3']="e1611e",
        ['4']="99f111",['5']="f8e11e",['6']="68e996",['7']="f11244",['8']="696996",['9']="699716",
        ['/']="112448",[':']="040040",['.']="000004",['!']="444404",['-']="00e000",[' ']="000000"
    };
    void Label(string s,int x,int y,uint color,int scale=1,bool center=true){
        if(center)x-=(s.Length*5-1)*scale/2;
        foreach(char letter in s){
            string lines=letters[letter];
            for(int j=0;j<6;j++){
                int row=Convert.ToInt32(lines[j].ToString(),16);
                for(int i=0;i<4;i++)
                    if((row&(8>>i))!=0)Box(x+scale*i,y+scale*j,scale,scale,color);
            }
            x+=5*scale;
        }
    }
    void Paint(){
        scroll=(int)Round(cam);
        Landscape();
        Gate();
        for(int i=0;i<route.Length;i++){
            var l=route[i]; int x=l.X-scroll;
            if(x>490 || x+l.Width< -10) continue;
            Island(x,(int)Round(l.Top(time)),l.Width,i);
        }
        foreach(var c in coins){
            if(c.Taken)continue;
            int x=c.X-scroll;
            if(x< -10 || x>490)continue;
            int y=(int)Round(route[c.Ledge].Top(time)-22+1.5*Sin(time*4+c.X*.075));
            Coin(x,y,time+c.X*.002);
        }
        if(dunk<=0)Cat((int)Round(px)-scroll,(int)Round(py));
        foreach(var s in sparks){
            int x=(int)s.x-scroll,y=(int)s.y;
            if(s.time>.26)Star(x,y,2,s.color); else Box(x,y,2,2,s.color);
        }
        Hud();
        var output=MemoryMarshal.Cast<byte,uint>(screen.GetPixelSpan());
        for(int y=0;y<270;y++){
            var line=output.Slice(1920*y,960);
            for(int i=0;i<480;i++)line[2*i]=line[2*i+1]=pixels[y*480+i];
            line.CopyTo(output.Slice(1920*y+960,960));
        }
        screen.NotifyPixelsChanged();
    }
}