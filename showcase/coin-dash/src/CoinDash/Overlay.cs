using static System.Math;
namespace CoinDash;
public partial class MainScene
{
    static readonly string[][] logo={
        new[]{"0111110","1111111","1100011","1100000","1100000","1100011","1111111","0111110"},
        new[]{"0111110","1111111","1100011","1100011","1100011","1100011","1111111","0111110"},
        new[]{"11111","11111","01110","01110","01110","01110","11111","11111"},
        new[]{"1100011","1110011","1111011","1111011","1101111","1101111","1100111","1100011"},
        new[]{"1111110","1111111","1100111","1100011","1100011","1100111","1111111","1111110"},
        new[]{"0111110","1111111","1100011","1100011","1111111","1111111","1100011","1100011"},
        new[]{"0111111","1111111","1100000","1111110","0111111","0000011","1111111","1111110"},
        new[]{"1100011","1100011","1100011","1111111","1111111","1100011","1100011","1100011"}
    };
    void Logo(){
        int top=37+(int)Round(1.5*Sin(time*3));
        for(int i=0;i<3;i++){
            int len=12+9*(i%2);
            Box(102-len,top+11+7*i,len,3,Gold);
            Box(378,top+11+7*i,len,3,White);
        }
        for(int layer=0;layer<4;layer++){
            int left=109;
            for(int n=0;n<logo.Length;n++){
                var glyph=logo[n]; bool gold=n<4;
                for(int j=0;j<32;j++){
                    int x=left+(31-j)/4,y=top+j;
                    for(int i=0;i<glyph[0].Length;i++,x+=4){
                        if(glyph[j/4][i]=='0')continue;
                        if(layer==0)Box(x-3,y-2,10,12,0x3b2143);
                        if(layer==1)Box(x-2,y-2,8,10,Ink);
                        if(layer==2)Box(x-1,y+1,6,5,gold?0xc25522u:0x88639bu);
                        if(layer==3){
                            uint color=gold?j<4?0xffff93u:j<16?0xffe350u:j<27?0xffb820u:0xff9222u
                                           :j<16?0xffffffu:j<27?0xfff6e8u:0xffdddbu;
                            if(j%4==0 && (j==0 || glyph[j/4-1][i]=='0'))color=0xffffff;
                            Box(x,y,4,1,color);
                        }
                    }
                }
                left+=glyph[0].Length*4+4+(n==3?12:0);
            }
        }
        Star(113,top+4,5,White); Star(340,top+32,4,White);
        Star(91,top-4,3,Gold); Star(390,top+3,3,Gold);
    }
    void Arrow(int x,int y,int dir,uint color){
        for(int j=-4;j<=4;j++)Box(x+(3-Abs(j))*dir-1,y+j,3,1,color);
        Box(x-5,y-1,11,3,color);
    }
    void Key(int x,int y,int w,string text){
        Box(x,y+1,w,12,0x997ba8); Box(x,y,w,11,White);
        Label(text,x+w/2,y+3,Ink);
    }
    void Hud(){
        Panel(10,10,90,23); Coin(23,21);Label($"{Coins:00}",46,16,Gold,2);Label($"/{Total}",76,16,White,2);
        Panel(359,10,79,23);
        Box(368,16,2,12,White);Box(370,16,9,6,0xff5361);Box(370,16,6,1,0xffbe73);
        Label($"STAGE {Stage}/3",407,19,White);
        Panel(445,10,24,23);Box(453,16,3,11,White);Box(459,16,3,11,White);
        if(intro && !paused){
            if(Stage==1)Logo();
            else{
                Panel(147,39,186,33);
                Label(Stage==2?"JADE HEIGHTS":"STARFALL RIDGE",240,50,White,2);
            }
            if(awaitRelease){
                Panel(161,235,158,25); Label("RELEASE TO START",240,244,White);
            }else if(!touch){
                Panel(141,235,198,25);
                Key(152,241,14,"A"); Key(169,241,14,"D"); Label("MOVE",201,244,White);
                Box(224,241,1,12,0x6f537c);
                Key(239,241,42,"SPACE");Label("JUMP",306,244,White);
            }
        }
        if(!intro && !won && !paused){
            if(Coins==Total){
                Panel(193,11,94,19); Label("GATE OPEN",233,18,Gold); Arrow(275,20,1,Gold);
            }else if(!coins.Any(c=>!c.Taken && c.X>px-22)){
                Panel(188,11,104,19); Arrow(201,20,-1,Gold);Label("MISSED COINS",247,18,White);
            }
        }
        if(touch && !paused && !won){
            for(int i=0;i<2;i++){
                int x=14+i*63,d=i*2-1;
                Panel(x,227,49,30,pad.Values.Any(v=>v.direction==d)?0x755287u:Ink);
                Arrow(x+24,242,d,White);
            }
            Panel(404,227,60,30);
            Label("JUMP",434,236,White,2);
        }
        if(won || paused){
            for(int i=0;i<pixels.Length;i++)pixels[i]=0xff000000|Mix(pixels[i],Ink,.54);
            Panel(112,76,256,119,0x332545);
            Label(won?"DASH COMPLETE!":"PAUSED",240,92,Gold,2);
            if(won){
                Coin(207,125);
                Label("72/72",251,120,White,2);
                Label($"TIME {elapsed:0.00} S   FALLS {Falls}",240,144,White);
            }else{
                Label("COLLECT ALL 24 COINS",240,119,White);
                Label("THEN REACH THE RED GATE",240,132,White);
                Label(touch?"TAP TO RESTART GAME":"R  RESTART GAME",240,148,Gold);
            }
            Label(won?"SPACE OR TAP TO PLAY AGAIN":"P OR TAP TO RESUME",240,173,White);
        }
    }
}