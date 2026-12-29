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
        public double[][] hair { get; set; }
        public readonly double[] coords=new double[8];
        public double Interpolate(double breath, double open, double swing) {
            var a=frames[0]; var b=frames[1]; var c=frames[2]; var d=frames[3];
            for(int i=0;i<8;i++)
                coords[i]=((1-open)*a.xy[i]+open*b.xy[i])*(1-breath)+((1-open)*c.xy[i]+open*d.xy[i])*breath;
            if(hair!=null && swing!=0) {
                int k=swing<0 ? 0 : 2;
                for(int i=0;i<8;i++) {
                    double end=hair[k][i]*(1-breath)+hair[k+1][i]*breath;
                    coords[i]+=(end-coords[i])*Math.Abs(swing);
                }
            }
            return ((1-open)*a.opacity+open*b.opacity)*(1-breath)+((1-open)*c.opacity+open*d.opacity)*breath;
        }
    }
    public sealed class Model {
        public string[] textures { get; set; }
        public string atlas { get; set; }
        public Part[] parts { get; set; }
        public Mesh[] meshes { get; set; }
        public string rest { get; set; }
    }
    public sealed class Mesh {
        public string role { get; set; }
        public int page { get; set; }
        public int mask { get; set; }
        public int[] tone { get; set; }
        public byte[] clip;
        public int hair;
        public int cols { get; set; }
        public int rows { get; set; }
        public int offset { get; set; }
        public int[] indices { get; set; }
        public double[] uv { get; set; }
    }

    // Pbgra32 keeps translucent hair edges free of dark halos.
    sealed class Texture {
        public readonly int w,h;
        public readonly uint[] pixels;
        public Texture(string file, bool downsample=false, int decodeWidth=0) {
            BitmapSource src;
            using(var stream=File.OpenRead(file)) {
                if(decodeWidth==0)
                    src=BitmapFrame.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
                else {
                    var bmp=new BitmapImage();
                    bmp.BeginInit();
                    bmp.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
                    bmp.CacheOption=BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth=decodeWidth;
                    bmp.StreamSource=stream;
                    bmp.EndInit();
                    src=bmp;
                }
            }
            src=new FormatConvertedBitmap(src,PixelFormats.Pbgra32,null,0);
            if(downsample) src=new TransformedBitmap(src,new ScaleTransform(.5,.5));
            w=src.PixelWidth; h=src.PixelHeight;
            pixels=new uint[w*h];src.CopyPixels(pixels,4*w,0);
        }
        public Texture(int width,int height) {w=width; h=height; pixels=new uint[w*h];}
        // Grade only the braid's isolated atlas rectangle, before filtering the material.
        public void Tone(Mesh mesh) {
            int x0=w,y0=h,x1=0,y1=0;
            for(int j=0;j<mesh.uv.Length;j+=2) {
                double u=mesh.uv[j]*w,v=mesh.uv[j+1]*h;
                x0=Math.Min(x0,(int)u); y0=Math.Min(y0,(int)v);
                x1=Math.Max(x1,(int)Math.Ceiling(u)); y1=Math.Max(y1,(int)Math.Ceiling(v));
            }
            for(int y=y0;y<y1;y++) for(int x=x0;x<x1;x++) {
                int k=y*w+x;
                uint c=pixels[k]; int a=(int)(c>>24);
                if(a==0) continue;
                int index=3*((int)(c>>16&255)*255/a);
                uint result=c&0xff000000;
                for(int channel=0;channel<3;channel++) {
                    int shift=16-channel*8;
                    int value=(int)(c>>shift&255)+mesh.tone[index+channel]*a/255;
                    result|=(uint)Math.Max(0,Math.Min(a,value))<<shift;
                }
                pixels[k]=result;
            }
        }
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
    readonly Texture atlas, eyes=new Texture(420,260), lipBase=new Texture(420,260);
    readonly Texture[] pages;
    readonly float[] restPose;
    readonly Point[] contacts=new Point[3];
    public bool Pro { get { return pages!=null; } }
    readonly Texture collar=new Texture(260,235);
    readonly Texture ear=new Texture(70,104);
    readonly Point neckStart,neckEnd,chin;
    readonly double units;
    readonly Dictionary<string,Texture> face=new Dictionary<string,Texture>();
    readonly Part[] parts;
    readonly Mesh[] meshes;
    readonly float[] geometry;
    readonly Vertex[] vertices;
    bool nativeFrame;
    public bool Native { get; private set; }
    public int NativeFrames { get; private set; }
    readonly uint[] pixels;
    readonly byte[] hairHits;
    readonly int width,height;
    readonly double scale;
    public Puppet(string dir, Model model, int size) {
        width=size*11/16; height=size; scale=size/1600.0;
        image=new WriteableBitmap(width,height,96,96,PixelFormats.Pbgra32,null);
        pixels=new uint[width*height];
        hairHits=new byte[pixels.Length];
        // Cover the baked smile only while the narrower, rounded mouth is open.
        for(int y=197;y<231;y++) for(int x=174;x<260;x++) {
            double r=(x-216)*(x-216)/1521.0+(y-214)*(y-214)/196.0;
            if(r<1) lipBase.pixels[y*420+x]=Texture.Fade(0xfffbe0d7,(uint)(256*Math.Min(1,(1-r)*5)));
        }
        parts=model.parts;
        meshes=model.meshes;
        if(meshes!=null) {
            int count=0,max=0;
            foreach(var mesh in meshes) {
                count+=1+mesh.uv.Length;
                max=Math.Max(max,mesh.uv.Length/2);
            }
            geometry=new float[count];
            vertices=new Vertex[max];
            Native=true;
        }
        if(model.textures!=null) {
            pages=Array.ConvertAll(model.textures, file=>new Texture(Path.Combine(dir,file),true,1024));
            restPose=new float[geometry.Length];
            Buffer.BlockCopy(Convert.FromBase64String(model.rest),0,restPose,0,restPose.Length*4);
            foreach(var mesh in meshes) {
                if(mesh.mask>=0) meshes[mesh.mask].clip=new byte[pixels.Length];
                if(mesh.tone!=null) pages[mesh.page].Tone(mesh);
                if(mesh.role=="ponytail_R") mesh.hair=4;
                if(mesh.role=="ponytail_L") mesh.hair=5;
                if(mesh.role=="front_hair") mesh.hair=6;
            }
            return;
        }
        atlas=new Texture(Path.Combine(dir,model.atlas),size<=800);
        string[] expected={"01_Uniform","02_Bow","03_Head","04_Braid_R","05_Braid_L","06_Ahoge","07_MouthOpen","08_EyeOpen_R","09_EyeOpen_L"};
        for(int i=0;i<expected.Length;i++)
            if(parts[i].name!=expected[i]) throw new InvalidDataException("Monica part order");
        // The backing hair shares a drawable with the face. Mark just the
        // collar/neck in the shirt UVs so it can pass in front of the back hair.
        neckStart=UV(parts[0],459,765);
        neckEnd=UV(parts[0],646,939);
        chin=UV(parts[2],565,856);
        units=110/(UV(parts[2],675,856).X-chin.X);
        BuildEar();
        // The original shirt also contains a copy of the bow. Use the ribbon's
        // own silhouette as a navy underlay before drawing its moving mesh.
        var ribbon=parts[1];
        var rest=ribbon.frames[1].xy;
        for(int y=1;y<collar.h-1;y++) for(int x=1;x<collar.w-1;x++) {
            double u=(420.5+x-rest[2])/(rest[0]-rest[2]);
            double v=(920.5+y-rest[3])/(rest[7]-rest[3]);
            if(u<0 || u>1 || v<0 || v>1) continue;
            if((atlas.Sample(Quad(ribbon.uv,0,u,v)*atlas.w-.5,Quad(ribbon.uv,1,u,v)*atlas.h-.5)>>24)<64) continue;
            for(int j=-1;j<=1;j++) for(int i=-1;i<=1;i++) collar.pixels[(y+j)*collar.w+x+i]=0xff302d43;
        }
        foreach(string name in new[]{"Neck","LidBase","Blush","Sclera","Iris_L","Iris_R","Shade","Glint","Tear","Sweat","Frown","Shock","Shy"}) {
            var layer=new Texture(Path.Combine(dir,"Face",name+".png"));
            if(layer.w!=420 || layer.h!=260) throw new InvalidDataException(name);
            face.Add(name,layer);
        }
    }
    Point UV(Part part,double x,double y) {
        var rest=part.frames[1].xy;
        double u=(x-rest[2])/(rest[0]-rest[2]), v=(y-rest[3])/(rest[7]-rest[3]);
        return new Point(Quad(part.uv,0,u,v)*atlas.w-.5,Quad(part.uv,1,u,v)*atlas.h-.5);
    }
    // A small cel-shaded pinna sits between the temple and the side lock.
    // Draw it once, then uncover it progressively from behind the lock.
    void BuildEar() {
        var shape=new DrawingVisual();
        var ink=new SolidColorBrush(Color.FromRgb(123,70,56));
        var skin=new SolidColorBrush(Color.FromRgb(252,220,207));
        var shade=new SolidColorBrush(Color.FromRgb(225,166,149));
        using(var c=shape.RenderOpen()) {
            c.DrawGeometry(skin,new Pen(ink,1.6),Geometry.Parse("M58,16 C38,-4 9,10 6,40 C3,67 26,87 61,96 Q54,57 58,16Z"));
            c.DrawGeometry(shade,null,Geometry.Parse("M15,48 C15,17 35,9 51,28 Q56,35 48,39 Q34,38 29,49 Q24,54 15,48Z"));
            c.DrawGeometry(shade,null,Geometry.Parse("M31,57 Q31,41 49,42 Q44,60 52,72 Q32,68 31,57Z"));
            c.DrawGeometry(null,new Pen(ink,1.2),Geometry.Parse("M15,46 C15,16 37,10 51,29 Q54,34 48,38 Q32,38 29,51"));
        }
        var bitmap=new RenderTargetBitmap(ear.w,ear.h,96,96,PixelFormats.Pbgra32);
        bitmap.Render(shape);
        bitmap.CopyPixels(ear.pixels,4*ear.w,0);
    }
    // Lower jaw silhouette in 03_Head, from x=410 to 710 every 10 canvas units.
    static readonly int[] jawEdge={743,764,779,790,799,806,813,819,825,830,835,839,844,848,852,856,
                                  856,853,849,844,839,834,828,822,816,809,802,793,782,766,741};
    double reveal;
    // Keep the ear and its occluding locks on the same moving head mesh.
    uint HeadPixel(uint color,double u,double v,bool neck) {
        double y=(v-chin.Y)*units;
        if(neck) {
            double x0=(u-chin.X)*units;
            // The lower side locks pass in front of the collar.
            if(x0<Math.Min(-113,-141+.56*y) || x0>Math.Max(85,119-.46*y)) return color;
            double at=15.5+x0*.1;
            int i=(int)at;
            if(at<0 || i>=jawEdge.Length-1) return color;
            double cover=jawEdge[i]+(at-i)*(jawEdge[i+1]-jawEdge[i])-856-y;
            if(cover<=0) return 0;
            if(cover<1) return Texture.Fade(color,(uint)(cover*256));
        }
        if(reveal<=0 || y< -214 || y> -111) return color;
        double x=(u-chin.X)*units;
        double d=y+176;
        double lockEdge=pose.Yaw>0 ? 222-.24*d-.0009*d*d : 217-.25*d;
        double gap=(pose.Yaw>0?-x:x)-lockEdge;
        if(gap<=0 || gap>34) return color;
        double fringe=pose.Yaw>0 ? 220-.66*d-.005*d*d : 211-.82*d-.011*d*d;
        double coverEar=Math.Min(gap,Math.Abs(x)-fringe-1);
        if(coverEar<=0) return color;
        uint pinna=ear.Sample(53*reveal-1.85*gap,y+214);
        if(coverEar<1) pinna=Texture.Fade(pinna,(uint)(coverEar*256));
        return Texture.Over(pinna,color);
    }
    void Eye(bool right,double open) {
        Texture iris=face[right?"Iris_R":"Iris_L"], white=face["Sclera"], shade=face["Shade"], star=face["Glint"];
        double dx=pose.GazeX*(nativeFrame?5:11), dy=pose.GazeY*(nativeFrame?3:7);
        double aperture=.07+.93*open+.20*pose.Shock;
        int from=right?63:270;
        uint glint=(uint)(256*pose.Happy);
        for(int y=32;y<127;y++)
            for(int x=from;x<from+100;x++) {
                int k=y*420+x;
                uint mask=white.pixels[k]>>24;
                if(mask==0) continue;
                double v=77+(y-77)*aperture+14*(1-open)-dy*Math.Min(1,Math.Max(0,(y-39)/18.0));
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
    Point Node(Mesh mesh,int i) {
        int k=mesh.offset+1+2*i;
        return new Point(geometry[k],geometry[k+1]);
    }
    // Same diagonal as the exported grid. Interpolate overlays and contact
    // points on the live triangles, including the non-rigid eye and lip meshes.
    Point Surface(int layer,double u,double v) {
        Mesh m=meshes[layer];
        double x=u*m.cols,y=v*m.rows;
        int col=Math.Max(0,Math.Min(m.cols-1,(int)x)),row=Math.Max(0,Math.Min(m.rows-1,(int)y));
        int a=row*(m.cols+1)+col,b=a+m.cols+2;
        x-=col; y-=row;
        Point p=Node(m,a);
        return p+(Node(m,b)-p)*Math.Min(x,y)+(Node(m,x>y?a+1:b-1)-p)*Math.Abs(x-y);
    }
    void DrawMesh(int layer,double opacity) {
        var m=meshes[layer];
        var rest=layer>=1 && layer<=9 ? parts[layer-1].frames[1].xy : null;
        uint alpha=(uint)(256*Math.Min(1,opacity));
        if(alpha==0) return;
        for(int i=0;i<m.uv.Length/2;i++) {
            var p=Node(m,i);
            if(rest!=null) {
                double u=(i%(m.cols+1))/(double)m.cols,v=(i/(m.cols+1))/(double)m.rows;
                p=pose.Overlay(p,Quad(rest,0,u,v),Quad(rest,1,u,v),layer);
            }
            vertices[i]=new Vertex { x=p.X*scale-.5,y=p.Y*scale-.5,
                u=m.uv[2*i]*atlas.w-.5,v=m.uv[2*i+1]*atlas.h-.5 };
        }
        var ix=m.indices;
        for(int i=0;i<ix.Length;i+=3)
            Triangle(vertices[ix[i]],vertices[ix[i+1]],vertices[ix[i+2]],atlas,alpha,layer);
    }
    void Draw(int layer, Texture tex, double opacity, int cols, int rows,
              double x0=0,double y0=0,double x1=0,double y1=0) {
        if(opacity<.004) return;
        if(nativeFrame && tex==atlas) { DrawMesh(layer,opacity); return; }
        uint alpha=(uint)(Math.Min(1,opacity)*256);
        var part=parts[layer-1];
        var rest=part.frames[1].xy;
        bool patch=tex!=atlas;
        for(int j=0;j<=rows;j++) {
            Vertex previous=new Vertex(), aboveLeft=new Vertex();
            for(int i=0;i<=cols;i++) {
                double u=(double)i/cols, v=(double)j/rows;
                Vertex pt=new Vertex();
                if(layer==7 && patch) {
                    pt.u=199+34*u;
                    pt.v=195+45*v;
                } else if(patch) {
                    double x=x0+(x1-x0)*u, y=y0+(y1-y0)*v;
                    pt.u=x-(tex==collar?420.5:350.5);
                    pt.v=y-(tex==collar?920.5:layer==1?730.5:550.5);
                    u=(x-rest[2])/(rest[0]-rest[2]);
                    v=(y-rest[3])/(rest[7]-rest[3]);
                } else {
                    pt.u=Quad(part.uv,0,u,v)*tex.w-.5;
                    pt.v=Quad(part.uv,1,u,v)*tex.h-.5;
                }
                if(layer==7 && !nativeFrame) u=.5+(u-.5)*pose.LipWidth;
                Point p=nativeFrame ? pose.Overlay(Surface(layer,u,v),Quad(rest,0,u,v),Quad(rest,1,u,v),layer)
                    : pose.Project(Quad(part.coords,0,u,v),Quad(part.coords,1,u,v),layer,part.hair!=null);
                pt.x=p.X*scale-.5; pt.y=p.Y*scale-.5;
                Vertex above=row[i];
                if(i>0 && j>0) {
                    Triangle(aboveLeft,above,pt,tex,alpha,layer);
                    Triangle(aboveLeft,pt,previous,tex,alpha,layer);
                }
                row[i]=pt; aboveLeft=above; previous=pt;
            }
        }
    }
    // Scan each triangle with half-open edges to avoid seams on shared pixels.
    void Triangle(Vertex a,Vertex b,Vertex c,Texture tex,uint alpha,int layer,Mesh mesh=null) {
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
                if(mesh!=null) {
                    if(mesh.clip!=null) {mesh.clip[k]=(byte)(color>>24); continue;}
                    if(mesh.mask>=0) color=Texture.Fade(color,(uint)(meshes[mesh.mask].clip[k]+1));
                    if((color>>24)>64 && alpha>64) hairHits[k]=(byte)(layer==6 && y>height*.145 ? 0 : layer);
                }
                if(tex==atlas && layer==1 && u>=neckStart.X && u<neckEnd.X &&
                   v>=neckStart.Y && v<neckEnd.Y && (color>>24)>160) {
                    // Outside the neck only the navy ruffle covers the back hair.
                    double offset=(u-neckStart.X)*units;
                    if((offset>=25 && offset<166) || (color&255)>((color>>16)&255)) hairHits[k]=1;
                }
                if(tex==atlas && layer==3) color=HeadPixel(color,u,v,hairHits[k]==1);
                if(alpha<256) color=Texture.Fade(color,alpha);
                if(mesh==null && layer>=4 && layer<=6 && (color>>24)>64) hairHits[k]=(byte)layer;
                pixels[k]=Texture.Over(color,pixels[k]);
            }
        }
    }
    public int HairAt(double u, double v) {
        if(!(u>=0 && u<1 && v>=0 && v<1)) return 0;
        int hit=hairHits[(int)(v*height)*width+(int)(u*width)];
        return hit>=4 ? hit : 0;
    }
    public void BrushAcross(Point from, Point to) {
        Vector move=to-from;
        if(move.LengthSquared==0) return;
        // A quick swipe can jump over the thin curl between two mouse events.
        int steps=Math.Min(128,1+(int)(move.Length*width/3));
        int last=HairAt(from.X,from.Y);
        for(int i=1;i<=steps;i++) {
            Point p=from+move*((double)i/steps);
            int hair=HairAt(p.X,p.Y);
            if(hair!=0 && hair!=last)
                pose.Brush(hair,move.X==0 ? (hair==4 ? -1 : 1) : Math.Sign(move.X));
            last=hair;
        }
    }
    Point Landmark(double x,double y) {
        if(Pro) return contacts[y<500 ? 0 : x<550 ? 1 : 2];
        if(!nativeFrame) return pose.Project(x,y-15*pose.Breath,3);
        var r=parts[2].frames[1].xy;
        return pose.Overlay(Surface(3,(x-r[2])/(r[0]-r[2]),(y-r[3])/(r[7]-r[3])),x,y,3);
    }
    public int Contact(double u,double v) {
        int hair=HairAt(u,v);
        if(hair!=0) return hair;
        // A desktop-sized curl can be thinner than the pointer.
        if(v<.22 || v>.55) {
            for(int r=6;r<=24;r+=6) for(int i=-1;i<=1;i++) for(int j=-1;j<=1;j++) {
                hair=HairAt(u+i*r/1100.0,v+j*r/1600.0);
                if(hair!=0) return hair;
            }
        }
        var here=new Point(u*1100,v*1600);
        Point crown=Landmark(557,389);
        if(Math.Abs(here.X-crown.X)<192 && Math.Abs(here.Y-crown.Y)<132) return 1;
        Point cheek=Landmark(448,697);
        if(Math.Abs(here.X-cheek.X)<78 && Math.Abs(here.Y-cheek.Y)<61) return 2;
        cheek=Landmark(683,697);
        return Math.Abs(here.X-cheek.X)<78 && Math.Abs(here.Y-cheek.Y)<61 ? 3 : 0;
    }
    public void Touch(double u,double v) {
        int part=Contact(u,v);
        if(part!=0) { pose.Hold(part);pose.Release(); }
    }
    public void Fallback() { Native=false; Render(); }
    void DrawPro() {
        int cheek=1;
        foreach(var mesh in meshes) {
            int start=mesh.offset;
            uint alpha=(uint)(geometry[start]*256+.5);
            if(mesh.clip!=null) {
                Array.Clear(mesh.clip,0,mesh.clip.Length);
            } else if(alpha==0 && mesh.role!="cheek_blush") continue;
            Texture tex=pages[mesh.page];
            var uv=mesh.uv;
            int anchor=mesh.role=="face_base" ? 0 : mesh.role=="cheek_blush" ? cheek++ : -1;
            double nearest=double.MaxValue;
            for(int j=0;j<uv.Length;j+=2) {
                int n=start+1+j;
                var p=pose.ProPoint(geometry[n],geometry[n+1],restPose[n+1],mesh.hair);
                if(anchor>=0) {
                    double dx=restPose[n]-(anchor==0?550:anchor==1?450:680);
                    double dy=restPose[n+1]-(anchor==0?389:690);
                    if(dx*dx+dy*dy<nearest) {nearest=dx*dx+dy*dy;contacts[anchor]=p;}
                }
                vertices[j/2]=new Vertex {x=p.X*scale-.5,y=p.Y*scale-.5,
                    u=uv[j]*tex.w-.5,v=uv[j+1]*tex.h-.5};
            }
            if(alpha==0 && mesh.clip==null) continue;
            int[] ix=mesh.indices;
            for(int j=0;j<ix.Length;j+=3)
                Triangle(vertices[ix[j]],vertices[ix[j+1]],vertices[ix[j+2]],tex,alpha,mesh.hair,mesh);
        }
    }
    public void Render(string frame=null) {
        nativeFrame=frame!=null && Native;
        if(nativeFrame) {
            var bytes=Convert.FromBase64String(frame);
            if(bytes.Length!=geometry.Length*4) throw new InvalidDataException("Cubism frame");
            Buffer.BlockCopy(bytes,0,geometry,0,bytes.Length);
            NativeFrames++;
        }
        Array.Clear(pixels,0,pixels.Length);
        Array.Clear(hairHits,0,hairHits.Length);
        if(Pro) {
            DrawPro();
            image.WritePixels(new Int32Rect(0,0,width,height),pixels,4*width,0);
            return;
        }
        if(nativeFrame) DrawMesh(0,geometry[0]);
        for(int n=1;n<=9;n++) {
            double amount=n>=8 ? pose.Lid(n) : n==7 ? pose.Mouth : 1;
            double opacity=nativeFrame?geometry[meshes[n].offset]:parts[n-1].Interpolate(pose.Breath,amount,pose.Hair(n));
            if(n==1) {
                if(!nativeFrame) Draw(n,face["Neck"],1,8,6,371,750,726,970);
                Draw(n,atlas,opacity,12,22);
                Draw(n,collar,1,8,7,420,920,680,1155);
            } else if(n==3) {
                double t=Math.Max(0,(Math.Abs(pose.Yaw)-.18)/.82);
                reveal=nativeFrame?0:t*t*(3-2*t);
                Draw(n,atlas,opacity,38,48);
                // Hide the baked closed lashes exactly when the open lid is visible.
                if(pose.Lid(8)>=.10) Draw(n,face["LidBase"],1,7,3,391,610,565,657);
                if(pose.Lid(9)>=.10) Draw(n,face["LidBase"],1,7,3,565,610,744,657);
                Draw(n,face["Blush"],pose.Blush,12,4,385,660,739,745);
                double closed=pose.Mouth<.075 ? 1 : 0;
                Draw(n,lipBase,1-closed,6,4,520,746,612,783);
                Draw(n,face["Frown"],closed*Math.Min(1,2*(pose.Sad+pose.Worried)),5,3,515,740,620,802);
                Draw(n,face["Shock"],closed*Math.Min(1,2*pose.Shock),5,3,515,740,620,802);
                Draw(n,face["Shy"],closed*Math.Min(1,2*pose.Shy+pose.Cheek),5,3,515,740,620,802);
                Draw(n,face["Sweat"],pose.Worried,3,4,713,565,756,634);
            } else if(n>=8) {
                if(amount>=.10) {
                    Draw(n,atlas,1,6,5);
                    bool right=n==8;
                    Eye(right,amount);
                    Draw(n,eyes,1,6,5,right?410:618,578,right?515:712,677);
                    Draw(n,face["Tear"],pose.Sad*opacity,4,2,right?422:665,650,right?465:710,680);
                }
            } else if(n==7) {
                if(pose.Mouth>=.075) Draw(n,pose.Round>.5 ? face["Shock"] : atlas,1,6,4);
            }
            else Draw(n,atlas,opacity,5,11);
        }
        if(nativeFrame) for(int earLayer=10;earLayer<=11;earLayer++)
            DrawMesh(earLayer,geometry[meshes[earLayer].offset]);
        image.WritePixels(new Int32Rect(0,0,width,height),pixels,4*width,0);
    }
}
