using static System.Math;

namespace CoinDash;
public partial class MainScene
{
    void Pine(int x,int y,int size,uint tint){
        int w=size/5;
        Box(x-1,y-size,2,size,tint);
        for(int j=1;j<=4;j++){
            int h=j*size/5;
            for(int k=0;k<4;k++){
                int r=(j*k+1)*w/12+1;
                Box(x-r,y-size+h*3/4+k*size/18,2*r+1,size/16+1,tint);
            }
        }
    }

    void Temple(int x,int y,uint tint){
        Box(x,y-62,1,18,tint);
        for(int i=0;i<3;i++){
            int z=y-12-i*16,w=24-i*3;
            Box(x-w+9,z-4,2*w-18,17,tint);
            for(int k=-2;k<=2;k++)Box(x+k*4-1,z+5,2,3,0xffc391);
            for(int j=0;j<10;j++){
                int a=(int)(w*Pow((j+1)/10.0,1.42));
                Box(x-a,z-9+j,2*a+1,3,tint);
            }
            for(int d=-1;d<2;d+=2){
                Box(x+d*w-2,z-2,4,3,tint);Box(x+d*(w+2),z-4,1,3,tint);
            }
        }
    }
    void Cloud(int x,int y,int w,uint edge,uint body){
        Box(x-w/2-12,y,w+24,2,edge);
        for(int i=-w/2;i<=w/2;i+=6){
            int r=3+Hash(i,w)%6+(int)(8*(1-Abs(i*2.0/w)));
            Oval(x+i,y-r/2,r,r/2+1,edge);
            Oval(x+i,y-r/2+2,r,r/2,body);
        }
        Box(x-w/2-5,y+1,w+10,3,body);
        Box(x-w/2-18,y+6,w/2,1,body);
    }

    static readonly int[] cloudHeights={93,117,145,130,87,117};
    void Landscape(){
        uint top=Stage==3?0x1b1642u:Stage==2?0x297cbeu:0x624399u;
        uint mid=Stage==3?0x5a4298u:Stage==2?0x64dce1u:0xef7c99u;
        uint horizon=Stage==3?0xe54491u:Stage==2?0xfff6c1u:0xffdc92u;
        uint shadow=Stage==2?0x316e88u:0x523275u;
        int sun=257-scroll/22;
        for(int y=0;y<270;y++){
            uint c=y<85?Mix(top,mid,y/85.0):y<189?Mix(mid,horizon,(y-85)/79.0):Mix(mid,shadow,(y-189)/64.0);
            Box(0,y,480,1,c);
        }
        for(int i=0;i<78;i++){
            int x=Hash(i)%480,y=Hash(i,1)%(Stage==3?145:96);
            if(i%7==0)Star(x,y,2,0xffefc5);
            else Box(x,y,1,1,Mix(mid,White,.5+.4*Sin(time*3+i)));
        }
        for(int r=60;r>=32;r-=4){
            int h=(int)(r*.85);
            for(int j=-h;j<=h;j++){
                int w=(int)(r*Sqrt(1-j*j/(double)(h*h)));
                uint c=pixels[480*(132+j)+sun];
                Box(sun-w,132+j,2*w+1,1,Mix(c,Stage==3?0xae91fdu:0xffdf93u,.083));
            }
        }
        Oval(sun,132,30,30,Stage==3?0xc8f4ffu:0xfffdd5u);
        if(Stage==3)Oval(sun-9,125,24,23,0x7655a8);
        for(int i=0;i<27;i++){
            int x=(Hash(i,42)%600+600-(int)(time*2+scroll*.12)%600)%600-60;
            int y=80+Hash(i,30)%81;
            Box(x,y,12+Hash(i,50)%48,1+i%2,Mix(pixels[y*480+Max(0,Min(x,479))],White,.29));
        }
        for(int i=0;i<6;i++){
            int x=(i*113+705+25-(int)(scroll*.13+time*3)%680)%680-36;
            int y=cloudHeights[i];
            uint c=Mix(mid,horizon,(y-82)/74.0);
            Cloud(x,y,55+(i%3)*13,Mix(c,White,.57),Mix(c,White,.29));
        }
        for(int i=0;i<4;i++){
            int x=134+15*i-(int)(time*9+scroll*.3)%740;
            if(x< -10)x+=740;
            int y=101+Hash(i,45)%13;
            int flap=(int)Round(Sin(time*5+i)*1.3);
            Box(x,y,3,1,shadow); Box(x-2,y+flap,2,1,shadow);Box(x+3,y+flap,2,1,shadow);
        }

        for(int layer=0;layer<3;layer++){
            int parallax=(int)(scroll*(.11+layer*.14));
            uint tint=layer==0?Mix(mid,shadow,.30):layer==1?Mix(shadow,mid,.32):Mix(shadow,Ink,.23);
            for(int x=-6;x<486;x++){
                int q=x+parallax+80*(Stage-1);
                double wave=Cos((q-257)*.020);
                int h=147+layer*15+(int)(wave*23+Sin(q*.043+layer*2)*9+Sin(q*.14)*3+Sin(q*.28)*1.5)+Hash(q/3)%3;
                if(layer==2)h=195-(int)(Max(0,Cos((q-65)*.018))*40)+Hash(q/11)%5;
                if(h>=190)continue;
                Box(x,h,1,191-h,tint);
                if(layer==1 && q%5==0)Pine(x,h+6,10+Hash(q)%11,tint);
                if(layer==2){
                    if((q+447)%520==0)Temple(x,h+1,tint);
                    if(q%8==0)Pine(x,h+6,12+Hash(q)%19,tint);
                }
            }
            if(layer!=2){
                for(int y=155;y<190;y++){
                    for(int i=y*480;i<(y+1)*480;i++)
                        if(pixels[i]==(tint|0xff000000))pixels[i]=Mix(tint,horizon,(y-155)*.010)|0xff000000;
                }
            }
        }
        for(int j=0;j<81;j++){
            uint lake=Mix(Mix(mid,shadow,.12),Mix(shadow,Ink,.48),j/68.0);
            Box(0,190+j,480,1,lake);
            for(int i=0;i<13;i++){
                int k=Hash(j,i);
                int x=(k%520+520-(int)(scroll*.38+4*Sin(time*1.7+i)+520)%520)%520-20;
                Box(x,190+j,k%27,1,Mix(lake,(i%2==0?Ink:White),.13));
            }
            if(j%3==0 || j%7==0){
                int w=Hash(j)%30+7;
                Box(sun-w+(int)(Sin(j+time*3)*9),190+j,2*w,1,Mix(White,lake,.15+j/78.0));
            }
        }
        for(int i=0;i<23;i++){
            int x=(int)(Hash(i)%550+time*11+11*Sin(i+time)-scroll*.71+2200)%550-25;
            int y=(int)(Hash(i,7)%280+time*9+5*Sin(i*.4+time))%280;
            if(y<79)continue;
            Box(x,y,3,1,0xffb8ae);Box(x+1,y-1,2,1,0xffe7bd);
        }
    }
}