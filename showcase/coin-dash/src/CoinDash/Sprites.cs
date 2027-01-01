using static System.Math;

namespace CoinDash;
public partial class MainScene
{
    void Coin(int x,int y,double phase=-1){
        double cycle=phase<0?0:phase%2.1;
        int r=cycle<1.62?6:Max(1,(int)Round(6*Abs(Cos((cycle-1.62)*PI/.48))));
        Oval(x,y+1,r+1,7,0x733342u);
        Oval(x,y,r+1,7,0x8f4425u);
        Oval(x,y,r,6,0xff8b11u);
        Oval(x,y-1,r,5,0xffff85u);
        if(r>=3){
            Oval(x,y,r-2,4,0xd4640fu);
            Oval(x+1,y+1,r-2,3,0xffb31cu);
            Box(x,y-2,2,5,0xfff66bu);
            Box(x-1,y-1,4,3,Gold);
            Box(x,y-1,1,2,White);
            Box(x-r+2,y-5,3,2,0xffffffu);
        }
        if(phase>=0 && phase%1.25<.38) Star(x+5,y-5,phase%1.25<.2?4:2,0xffffffu);
    }

    void Cat(int x,int y){
        const uint fur=0xfff9e6u, shade=0xdfc6ceu, blush=0xff9085u, red=0xf53849u;
        bool air=ground<0, running=Abs(vx)>5 && !air;
        int stride=running?(int)(run/6)%4:0;
        int bob=squash>0?2:running?stride%2-1:(int)(Sin(time*3)>.55?1:0);
        void R(int a,int b,int w,int h,uint c)=>Box(x+(facing==1?a:1-a-w),y+b+bob,w,h,c);
        if(!air)Oval(x,y,11,2,0x1d3846u);
        int tail=air?-3:(int)Round(2*Sin(time*6));
        R(-12,-7,10,6,Ink); R(-15,-9+tail,6,7-tail,Ink);
        R(-14,-8+tail,4,5-tail,shade); R(-13,-8+tail,3,3,fur); R(-11,-6,8,4,shade);
        int kick=air?3:stride==1?3:stride==3?-1:0;
        for(int foot=-1;foot<=1;foot+=2){
            int fx=foot*(4+kick)-2,fy=(air && foot==1?-3:running && foot*(stride-2)>0?-2:0)-bob;
            R(fx-1,-6+fy,7,6,Ink); R(fx,-5+fy,5,4,foot==1?fur:shade);
        }
        R(-7,-12,14,9,Ink); R(-5,-11,11,7,shade); R(-2,-11,8,6,fur);
        R(-8,-10,6,5,Ink); R(-7,-9,4,3,fur);
        R(5,-10,5,5,Ink); R(5,-9,4,3,fur);
        for(int i=0;i<15;i++){
            int f=-13+(int)Round(1.7*Sin(i*.42-time*11))+(air?-i/3:0);
            R(-7-i,f-1,1,6,Ink); R(-7-i,f,1,4,0xb82045u); R(-7-i,f,1,2,red);
        }
        R(-8,-14,17,5,Ink); R(-7,-14,15,4,0xc02440u); R(-7,-13,15,2,red);
        R(4,-13,3,2,0xff9951u);

        R(-10,-25,21,11,Ink); R(-9,-26,19,13,Ink); R(-7,-27,15,15,Ink);
        R(-8,-25,17,10,fur); R(-9,-22,19,6,fur); R(-7,-16,15,3,shade); R(-7,-17,16,3,fur);
        for(int i=0;i<2;i++){
            int a=i==0?-9:4;
            R(a,-31,6,8,Ink); R(a+1,-32,3,2,Ink);
            R(a+(i==0?4:-2),-29,4,6,Ink);
            R(a+1,-30,3,7,fur); R(a+2,-28,3,5,fur);
            R(a+2,-28,2,3,blush);
        }
        R(-6,-25,14,3,fur); R(-4,-26,10,3,fur);
        R(-8,-19,3,2,blush); R(8,-19,2,2,blush);
        foreach(int eye in new[]{-4,5}){
            if(time%4.3>4.14)R(eye,-19,3,1,Ink);
            else{ R(eye,-22,3,5,Ink); R(eye,-22,1,1,0xffffffu); }
        }
        R(1,-18,2,1,Ink); R(0,-17,1,1,Ink); R(3,-17,1,1,Ink);
    }

    void Gate(){
        int x=exit-scroll, y=route[^1].Y;
        if(x>523)return;
        bool open=Coins==Total;
        if(open){
            for(int i=18;i>0;i--)Box(x-i,y-47,2*i,48,Mix(0xff9835u,White,1-i/18.0));
            for(int i=0;i<12;i++)Star(x+Hash(i)%33-16,y-(int)(time*32+i*13)%61,2,White);
        }
        for(int i=-1;i<=1;i+=2){
            int a=x+i*21;
            Box(a-4,y-58,9,58,Ink); Box(a-3,y-55,6,55,0xa32c42u); Box(a-2,y-54,3,54,0xff6651u);
            Box(a-5,y-8,11,8,Ink); Box(a-5,y-8,11,2,Gold);
            Box(a-12,y-58,24,4,Ink); Box(a+i*11-2,y-61,5,5,Ink);
        }
        Box(x-29,y-55,59,6,Ink); Box(x-28,y-54,57,3,0xff5945u);
        Box(x-29,y-45,59,5,Ink); Box(x-28,y-44,57,2,0xc73740u);
        Box(x-6,y-56,13,16,Ink); Star(x,y-48,4,Gold);
        if(!open){Panel(x-30,y-80,60,15); Label($"{Total-Coins} LEFT",x,y-75,Gold);}
    }

    void Island(int x,int y,int w,int index){
        int seed=41*index+Stage;
        bool cliff=index==0 || index==route.Length-1 || (index%4==0 && route[index].Lift==0);
        uint rim=Stage==3?0xf3a1ffu:0xa7f79cu, leaf=Stage==3?0xb65cc7u:0x31c890u;
        uint deep=Stage==3?0x763682u:0x177577u;
        for(int i=0;i<w;i+=4){
            int h=cliff?126:15+Min(11,Min(i,w-i)/2)+Hash(i,seed)%13;
            Box(x+i,y+3,Min(4,w-i),h,Ink);
            if(i%8==0 && i>2 && i<w-7){
                int d=Hash(i,seed)%7;
                Box(x+i,y+9,6,5+d,0x553257u); Box(x+i,y+14+d,4,3,0x382749u);
            }
        }
        for(int i=3;i<w-4;i+=9){
            int n=Hash(i,seed);
            for(int j=0;j<(cliff?6:1);j++){
                int k=Hash(j,n), z=y+16+11*j+k%6;
                if(k%3>0)Box(x+i,z,4+k%4,3+(k/3)%5,0x332544u);
                if(k%4==0)Box(x+i+1,z,3,2,0x503459u);
            }
            if(n%5==0){
                int a=x+i+1;
                for(int j=0;j<3+n%8;j++){
                    Box(a,y+6+j*4,2,5,deep);
                    Box(a+(j%2==0?-2:1),y+7+j*4,3,3,j%3==0?leaf:deep);
                }
            }
            if(n%4!=0){
                int b=x+i;
                Box(b-2,y-3,6,4,deep);Box(b-3,y-5,2,3,leaf);Box(b+2,y-6,2,4,leaf);Box(b,y-4,1,3,rim);
                if(n%3==0){
                    Box(b,y-9,1,7,deep); Box(b-2,y-10,5,3,0xff5871u);Box(b-1,y-11,3,5,0xff8791u);Box(b,y-9,1,1,Gold);
                }
            }
        }
        Box(x-1,y, w+2,6,Ink); Box(x,y-1,w,6,deep);
        Box(x,y,w,4,leaf); Box(x,y-1,w,2,rim);
        for(int i=1;i<w-3;i+=4){
            int n=Hash(i,seed);
            Box(x+i,y+3,4,n%7+2,deep); Box(x+i,y+1,4,n%5+1,leaf);
            if(n%3==1)Box(x+i,y,3,2,0xeaffe0u);
        }
        if(route[index].Lift!=0){
            for(int i=0;i<3;i++)Box(x+w/2-2-i,y+12+i,4+i*2,1,Gold);
            Box(x+w/2-1,y+15,2,4,Gold);
        }
    }
}