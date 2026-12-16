using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

sealed class Puppet {
    public sealed class Frame {
        public double[] xy { get; set; }
        public double opacity { get; set; }
    }
    public sealed class Part {
        public string name { get; set; }
        public double[] uv { get; set; }
        public Frame[] frames { get; set; }
        public readonly double[] coords=new double[8];
        public double Interpolate(double breath, double open) {
            var a=frames[0]; var b=frames[1]; var c=frames[2]; var d=frames[3];
            for(int i=0;i<8;i++)
                coords[i]=((1-open)*a.xy[i]+open*b.xy[i])*(1-breath)+((1-open)*c.xy[i]+open*d.xy[i])*breath;
            return ((1-open)*a.opacity+open*b.opacity)*(1-breath)+((1-open)*c.opacity+open*d.opacity)*breath;
        }
    }
    public sealed class Model {
        public string atlas { get; set; }
        public Part[] parts { get; set; }
    }

    // Pbgra32 keeps translucent hair edges free of dark halos.
    sealed class Texture {
        public readonly int w,h;
        public readonly uint[] pixels;
        public Texture(string file, bool downsample=false) {
            BitmapSource src;
            using(var stream=File.OpenRead(file))
                src=BitmapFrame.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            src=new FormatConvertedBitmap(src,PixelFormats.Pbgra32,null,0);
            if(downsample) src=new TransformedBitmap(src,new ScaleTransform(.5,.5));
            w=src.PixelWidth; h=src.PixelHeight;
            pixels=new uint[w*h];src.CopyPixels(pixels,4*w,0);
        }
        public Texture(int width,int height) {w=width; h=height; pixels=new uint[w*h];}
        const uint rb=0x00ff00ff;
        static uint Mix(uint a,uint b,uint t) {
            uint u=256-t;
            return ((((a&rb)*u+(b&rb)*t)>>8)&rb) | ((((a>>8)&rb)*u+((b>>8)&rb)*t)&0xff00ff00);
        }
        public static uint Fade(uint c,uint opacity) {return Mix(0,c,opacity);}
        public static uint Over(uint front,uint back) {
            uint alpha=front>>24;
            return alpha==255 ? front : alpha==0 ? back : front+Fade(back,256-alpha);
        }
        public uint Sample(double x,double y) {
            int i=(int)x, j=(int)y;
            if(x<0 || y<0 || i>=w-1 || j>=h-1) return 0;
            int k=j*w+i;
            uint u=(uint)((x-i)*256);
            return Mix(Mix(pixels[k],pixels[k+1],u),Mix(pixels[k+w],pixels[k+w+1],u),(uint)((y-j)*256));
        }
    }

    public readonly Motion pose=new Motion();
    public readonly WriteableBitmap image;
    readonly Texture atlas, eyes=new Texture(420,260);
    readonly Dictionary<string,Texture> face=new Dictionary<string,Texture>();
    readonly Part[] parts;
    readonly uint[] pixels;
    readonly int width,height;
    readonly double scale;
    public Puppet(string dir, Model model, int size) {
        width=size*11/16; height=size; scale=size/1600.0;
        image=new WriteableBitmap(width,height,96,96,PixelFormats.Pbgra32,null);
        pixels=new uint[width*height];
        atlas=new Texture(Path.Combine(dir,model.atlas),size<=800);
        parts=model.parts;
        string[] expected={"01_Uniform","02_Bow","03_Head","04_Braid_R","05_Braid_L","06_Ahoge","07_MouthOpen","08_EyeOpen_R","09_EyeOpen_L"};
        for(int i=0;i<expected.Length;i++)
            if(parts[i].name!=expected[i]) throw new InvalidDataException("Monica part order");
        foreach(string name in new[]{"Neck","LidBase","Blush","Sclera","Iris_L","Iris_R","Shade","Glint","Tear","Sweat","Frown","Shock","Shy"}) {
            var layer=new Texture(Path.Combine(dir,"Face",name+".png"));
            if(layer.w!=420 || layer.h!=260) throw new InvalidDataException(name);
            face.Add(name,layer);
        }
    }
    void Eye(bool right) {
        Texture iris=face[right?"Iris_R":"Iris_L"], white=face["Sclera"], shade=face["Shade"], star=face["Glint"];
        double dx=pose.GazeX*11, dy=pose.GazeY*7;
        double aperture=.07+.93*pose.Open+.20*pose.Shock;
        int from=right?63:270;
        uint glint=(uint)(256*pose.Happy);
        for(int y=32;y<127;y++)
            for(int x=from;x<from+100;x++) {
                int k=y*420+x;
                uint mask=white.pixels[k]>>24;
                if(mask==0) continue;
                double v=77+(y-77)*aperture-dy*Math.Min(1,Math.Max(0,(y-39)/18.0));
                uint eye=iris.Sample(x-dx,v);
                if(glint>0) eye=Texture.Over(Texture.Fade(star.Sample(x-dx,v),glint),eye);
                uint color=Texture.Over(shade.pixels[k],Texture.Over(eye,0xfffdfdff));
                eyes.pixels[k]=mask==255?color:Texture.Fade(color,mask);
            }
    }

    struct Vertex { public double x,y,u,v; }
    readonly Vertex[] row=new Vertex[40];
    // Core stores the four corners as TR, TL, BR, BL. Interpolate UVs too:
    // one braid is packed sideways in the Cubism atlas.
    static double Quad(double[] q,int axis,double u,double v) {
        return (q[axis+2]*(1-u)+q[axis]*u)*(1-v)+(q[axis+6]*(1-u)+q[axis+4]*u)*v;
    }
    void Draw(int layer, Texture tex, double opacity, int cols, int rows,
              double x0=0,double y0=0,double x1=0,double y1=0) {
        if(opacity<.004) return;
        uint alpha=(uint)(Math.Min(1,opacity)*256);
        var part=parts[layer-1];
        var rest=part.frames[1].xy;
        bool patch=tex!=atlas;
        for(int j=0;j<=rows;j++) {
            Vertex previous=new Vertex(), aboveLeft=new Vertex();
            for(int i=0;i<=cols;i++) {
                double u=(double)i/cols, v=(double)j/rows;
                Vertex pt=new Vertex();
                if(patch) {
                    double x=x0+(x1-x0)*u, y=y0+(y1-y0)*v;
                    pt.u=x-350.5; pt.v=y-(layer==1 ? 730.5 : 550.5);
                    u=(x-rest[2])/(rest[0]-rest[2]);
                    v=(y-rest[3])/(rest[7]-rest[3]);
                } else {
                    pt.u=Quad(part.uv,0,u,v)*tex.w-.5;
                    pt.v=Quad(part.uv,1,u,v)*tex.h-.5;
                }
                Point p=pose.Project(Quad(part.coords,0,u,v),Quad(part.coords,1,u,v),layer);
                pt.x=p.X*scale-.5; pt.y=p.Y*scale-.5;
                Vertex above=row[i];
                if(i>0 && j>0) {
                    Triangle(aboveLeft,above,pt,tex,alpha);
                    Triangle(aboveLeft,pt,previous,tex,alpha);
                }
                row[i]=pt; aboveLeft=above; previous=pt;
            }
        }
    }
    // Scan each triangle with half-open edges to avoid seams on shared pixels.
    void Triangle(Vertex a,Vertex b,Vertex c,Texture tex,uint alpha) {
        Vertex t;
        if(a.y>b.y) {t=a;a=b;b=t;}
        if(b.y>c.y) {t=b;b=c;c=t;}
        if(a.y>b.y) {t=a;a=b;b=t;}
        int start=Math.Max(0,(int)Math.Ceiling(a.y)), end=Math.Min(height,(int)Math.Ceiling(c.y));
        if(start>=end) return;
        double det=(b.x-a.x)*(c.y-a.y)-(b.y-a.y)*(c.x-a.x);
        if(Math.Abs(det)<1e-8) return;
        double du=((b.u-a.u)*(c.y-a.y)-(b.y-a.y)*(c.u-a.u))/det;
        double dv=((b.v-a.v)*(c.y-a.y)-(b.y-a.y)*(c.v-a.v))/det;
        for(int y=start;y<end;y++) {
            double f=(y-a.y)/(c.y-a.y);
            double x0=a.x+f*(c.x-a.x);
            double x1=y<b.y ? a.x+(y-a.y)*(b.x-a.x)/(b.y-a.y) : b.x+(y-b.y)*(c.x-b.x)/(c.y-b.y);
            int left=Math.Max(0,(int)Math.Ceiling(Math.Min(x0,x1)));
            int right=Math.Min(width,(int)Math.Ceiling(Math.Max(x0,x1)));
            double u=a.u+f*(c.u-a.u)+(left-x0)*du, v=a.v+f*(c.v-a.v)+(left-x0)*dv;
            int k=y*width+left;
            for(int x=left;x<right;x++,k++,u+=du,v+=dv) {
                uint color=tex.Sample(u,v);
                if(alpha<256) color=Texture.Fade(color,alpha);
                pixels[k]=Texture.Over(color,pixels[k]);
            }
        }
    }
    public void Render() {
        Array.Clear(pixels,0,pixels.Length);
        for(int n=1;n<=9;n++) {
            double amount=n>=8 ? pose.Open : n==7 ? pose.Mouth : 1;
            double opacity=parts[n-1].Interpolate(pose.Breath,amount);
            if(n==1) {
                Draw(n,face["Neck"],1,4,3,371,750,726,970);
                Draw(n,atlas,opacity,5,5);
            } else if(n==3) {
                Draw(n,atlas,opacity,32,36);
                // Hide the baked closed lashes exactly when the open lid is visible.
                if(pose.Open>=.27) Draw(n,face["LidBase"],1,14,3,391,610,744,657);
                Draw(n,face["Blush"],pose.Blush,12,4,385,660,739,745);
                double closed=1-Math.Min(1,pose.Mouth*4);
                Draw(n,face["Frown"],closed*Math.Min(1,2*(pose.Sad+pose.Worried+pose.Thinking)),5,3,515,740,620,802);
                Draw(n,face["Shock"],closed*Math.Min(1,2*pose.Shock),5,3,515,740,620,802);
                Draw(n,face["Shy"],closed*Math.Min(1,2*pose.Shy),5,3,515,740,620,802);
                Draw(n,face["Sweat"],pose.Worried,3,4,713,565,756,634);
            } else if(n>=8) {
                if(opacity>=.27) {
                    Draw(n,atlas,1,6,5);
                    bool right=n==8;
                    Eye(right);
                    Draw(n,eyes,1,6,5,right?410:618,578,right?515:712,677);
                    Draw(n,face["Tear"],pose.Sad*opacity,4,2,right?422:665,650,right?465:710,680);
                }
            } else if(n==7) Draw(n,atlas,Math.Min(1,opacity*2.8),4,2);
            else Draw(n,atlas,opacity,5,11);
        }
        image.WritePixels(new Int32Rect(0,0,width,height),pixels,4*width,0);
    }
}
