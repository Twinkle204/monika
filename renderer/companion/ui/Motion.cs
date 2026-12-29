using System;
using System.Windows;

sealed class Motion {
    sealed class Spring {
        public double x, speed, lastBrush=-1;
        public void Move(double target, double frequency, double damping, double dt) {
            speed += ((target - x) * frequency - 2 * damping * speed) * frequency * dt;
            x += speed * dt;
        }
    }
    // Normalized yaw, pitch and roll. Rotate a curved cross-section about its
    // joint, then carry the neck as a unit so a shoulder tilt never shears an eye.
    sealed class Joint {
        readonly Spring x=new Spring(), y=new Spring(), z=new Spring();
        public double X { get { return x.x; } }
        public double Y { get { return y.x; } }
        public double Z { get { return z.x; } }
        double sx,cx=1,sy,cy=1,sz,cz=1;
        public void Move(double yaw,double pitch,double roll,double frequency,double dt) {
            x.Move(yaw,frequency,.86,dt);
            y.Move(pitch,frequency,.86,dt);
            z.Move(roll,frequency,.86,dt);
        }
        public void Prepare(double amount) {
            sx=Math.Sin(amount*Limit(X)); cx=Math.Cos(amount*Limit(X));
            sy=Math.Sin(.75*amount*Limit(Y)); cy=Math.Cos(.75*amount*Limit(Y));
            sz=Math.Sin(.51*amount*Limit(Z)); cz=Math.Cos(.51*amount*Limit(Z));
        }
        public Vector Offset(double x,double y,double pivot,double depth) {
            double dy=y-pivot;
            double u=x*cx+depth*sx, v=dy*cy+(depth*cx-x*sx)*sy;
            return new Vector(u*cz-v*sz-x,v*cz+u*sz-dy);
        }
    }
    readonly Joint chest=new Joint(), waist=new Joint();
    Vector neck;
    // Preview drives the same nine axes as live input, in head / chest / waist order.
    public double[] Preview;

    // Quadratic interpolation hits all nine authored poses exactly, with continuous
    // velocity across center. Rows go from looking up to looking down.
    static double Curve(double a,double b,double c,double t) {
        return b+.5*t*((c-a)+t*(a+c-2*b));
    }
    static double Grid(double x,double y,double ul,double u,double ur,
                       double l,double center,double r,double dl,double d,double dr) {
        return Curve(Curve(ul,u,ur,x),Curve(l,center,r,x),Curve(dl,d,dr,x),y);
    }
    double chinX,chinY,fringeX;
    // Normalized lateral travel at the 32-degree limit of the A reference.
    const double MaxTurn=32*Math.PI/180;
    public double Yaw { get; private set; }
    void HeadPose(double x,double y) {
        double turn=Grid(x,y, -.520,0,.523, -MaxTurn,0,MaxTurn, -.532,0,.530);
        Yaw=Math.Sin(turn)/Math.Sin(MaxTurn);
        pitch=Grid(x,y, -.135,-.153,-.136, 0,0,0, .131,.145,.132);
        chinX=Grid(x,y, -3,0,3, -1,0,2, 2,0,-2);
        chinY=Grid(x,y, 3,4,3, 0,0,0, -4,-6,-4);
        fringeX=Grid(x,y, -7,0,8, -5,0,6, -2,0,3);
    }
    readonly Spring head = new Spring(), nod = new Spring(), tilt=new Spring(), tip = new Spring();
    readonly Spring left = new Spring(), right = new Spring();
    readonly Spring leftEnd = new Spring(), rightEnd = new Spring(), bow = new Spring();
    readonly Random random = new Random(37);
    double time, nextBlink=2.6, roll, pitch, baseSwing, curl;
    double shakeStart=-2, greetingStart=-5, patStart=-5, cheekStart=-5;
    double cheekSide, listening, dip, jaw, speech, accent, previousLevel, beatStart=-2;
    double stroke, pull, lift;
    int held, strand;
    readonly Spring pullX=new Spring(), pullY=new Spring();
    public double Pat, Cheek, LipWidth=1, Round;
    public bool Listening;
    double gestureStart=-1;
    string previousMood="neutral";
    public double GazeX, GazeY, Breath, Open=1, Mouth, Happy, Shy, Worried, Sad, Shock, Thinking;
    public double Blush { get { return Unit(Shy + .24*Happy + .45*Pat + .87*Cheek); } }
    static double Limit(double n) { return Math.Max(-1, Math.Min(n, 1)); }
    static double Unit(double n) { return Math.Max(0, Math.Min(n, 1)); }
    static double Smooth(double n) { n = Unit(n); return n*n*(3-2*n); }

    // Share the turn range across axes so distant pointers keep their direction.
    public static Vector LookDirection(double dx, double dy) {
        var offset=new Vector(dx/170,dy/128);
        return offset/Math.Sqrt(1+offset.LengthSquared);
    }

    public void Shake() {
        if(time-shakeStart>=1.2) shakeStart=time;
    }

    public void Greet() {
        if(time-greetingStart<2) return;
        greetingStart=time;
        if(nextBlink>time) nextBlink=Math.Max(nextBlink,time+1.6);
    }

    // 1 crown, 2/3 screen left/right cheek, 4/5 braids, 6 curl.
    public void Hold(int part) {
        held=part;
        pull=lift=0;
        if(part==1) { patStart=time; cheekStart=-5; Brush(6,-.65); }
        if(part==2 || part==3) { cheekStart=time; patStart=-5; cheekSide=part==2?-1:1; }
        if(part>=4) {
            if(strand!=part) pullX.x=pullY.x=pullX.speed=pullY.speed=0;
            strand=part;
        }
    }
    public void Drag(double dx,double dy) {
        pull=Limit(dx/115);
        lift=Limit(dy/85);
    }
    public void Release() {
        if(held==1) patStart=Math.Max(patStart,time-.63);
        if(held==2 || held==3) cheekStart=Math.Max(cheekStart,time-.74);
        held=0;
        pull=lift=0;
    }
    public double Lid(int layer) {
        bool touched=cheekSide<0 ? layer==8 : layer==9;
        return Open*(touched ? 1-Smooth(Cheek) : 1);
    }

    public void CloseMouth() { Mouth=Round=jaw=previousLevel=0; LipWidth=1; beatStart=-2; }

    // Screen left is the character's right braid. Only the touched spring gets an impulse.
    public void Brush(int layer, double direction) {
        if(direction==0 || layer<4 || layer>6) return;
        var end=layer==4 ? leftEnd : layer==5 ? rightEnd : tip;
        if(time-end.lastBrush<.25) return;
        end.lastBrush=time;
        end.speed=Limit(direction)*(layer==6 ? 16 : 11);
    }

    public double Hair(int layer) {
        double tug=layer==strand ? pullX.x : 0;
        if(layer==4) return Limit(leftEnd.x-left.x+tug);
        if(layer==5) return Limit(rightEnd.x-right.x+tug);
        if(layer==6) return Limit(curl+tug);
        return 0;
    }

    // Cubism's positive vertical and roll axes point opposite to screen space.
    public double[] Parameters(bool pro=false) {
        if(pro) {
            double sad=Unit(Sad+.72*Worried);
            double form=.61*Happy+.19*Shy+.46*Pat-.76*sad-.25*Shock+(LipWidth-1)/.58;
            double brow=.16*Happy-.27*Shy-.42*sad+.78*Shock;
            return new[] { 30*Limit(head.x), -30*Limit(nod.x), -30*Limit(tilt.x),
                10*chest.X, -10*chest.Y, -10*chest.Z,
                Breath, Lid(8), Lid(9), Mouth, Limit(form), .74*GazeX, -.63*GazeY,
                Blush, Unit(Happy+Pat), brow, sad, Shock, Thinking, Pat };
        }
        return new[] { 30*Limit(head.x), -30*Limit(nod.x), -30*Limit(tilt.x),
            10*chest.X, -10*chest.Y, -10*chest.Z, 10*waist.X, -10*waist.Y, -10*waist.Z,
            Breath, Lid(8), Lid(9), Mouth, (LipWidth-1)/.26, GazeX, -GazeY,
            Hair(4), Hair(5), Hair(6) };
    }

    // Pro already drives both hair joints in Cubism. Add only deliberate touches.
    public Point ProPoint(double x, double y, double restY, int hair) {
        var offset=waist.Offset(x-550,y,1540,118)*Smooth((1600-restY)/270);
        if(hair>=4) {
            var spring=hair==4 ? leftEnd : hair==5 ? rightEnd : tip;
            double influence=hair==6 ? Smooth((236-restY)/125) : Smooth((restY-1010)/231);
            if(hair==strand || time-spring.lastBrush<.68) {
                double swing=time-spring.lastBrush<.68 ? Hair(hair) : (hair==strand ? pullX.x : 0);
                offset.X+=influence*swing*(hair==6?29:48);
                if(hair==strand) offset.Y+=influence*pullY.x*(hair==6?21:37);
            }
        }
        return new Point(x+offset.X,y+offset.Y);
    }

    public void Step(double dt, double x, double y, string mood, double strength, double voice, char vowel='-') {
        dt = Math.Min(.1, Math.Max(0,dt));
        time += dt;
        double a = 1 - Math.Exp(-dt*7), target = Math.Sqrt(Unit(strength));
        double hello=time-greetingStart, touch=time-patStart, blush=time-cheekStart;
        if(held==1) touch=Math.Min(touch,.6);
        if(held==2 || held==3) blush=Math.Min(blush,.7);
        stroke+=((held==1?pull:0)-stroke)*a;
        // Accent a phrase onset, not every vowel. Movement decays over pauses.
        if(voice>.24 && previousLevel<.18 && time-beatStart>.54) beatStart=time;
        previousLevel=voice;
        speech+=((voice>.06?1:0)-speech)*(1-Math.Exp(-dt*(voice>.06?11:3)));
        accent=Smooth((time-beatStart)/.12)*Smooth((beatStart+.48-time)/.36)*speech;
        // Look up first, dip once, and ease the smile out after the head returns.
        double attend=Smooth(hello/.17)*Smooth((1.94-hello)/.72);
        double bowHead=Smooth((hello-.24)/.35)*Smooth((1.12-hello)/.53);
        double smile=Smooth((hello-.25)/.49)*Smooth((2-hello)/.75);
        Pat=Smooth(touch/.28)*Smooth((1.65-touch)/.66);
        Cheek=Smooth(blush/.25)*Smooth((1.9-blush)/.84);
        listening+=((Listening ? 1 : 0)-listening)*a;
        if(mood!=previousMood) { previousMood=mood; gestureStart=time; }
        // One gentle nod on a change of expression. Keep the existing head and hair springs.
        double progress=Unit((time-gestureStart)/.75);
        double gesture=Math.Pow(Math.Sin(progress*Math.PI),2)*target*
            (mood=="worried" || mood=="sad" ? .34 : mood=="happy" ? .23 : mood=="shy" ? .28 : 0);
        Happy += (Math.Max(mood=="happy" ? target : 0,.64*smile+.32*Pat)-Happy)*a;
        Shy += ((mood=="shy" ? target : 0)-Shy)*a;
        Worried += ((mood=="worried" ? target : 0)-Worried)*a;
        Sad += ((mood=="sad" ? target : 0)-Sad)*a;
        Shock += ((mood=="surprised" ? target : 0)-Shock)*a;
        Thinking += ((mood=="thinking" ? target : 0)-Thinking)*a;
        double phase=time*1.46+.13*Math.Sin(.71*time);
        double sway=Math.Sin(phase);
        Breath=.5-.48*Math.Cos(phase);
        // A glance away softens into eye contact without changing the emotional state.
        double glance=1-.58*Smooth((time-gestureStart-1.3)/1.1);
        double tx = x*(1-.55*Shy-.45*Thinking) + glance*(-.52*Shy + .56*Thinking);
        double ty = y*(1-.58*(Sad+Shy+Thinking)) + .58*Sad + glance*(.66*Shy-.56*Thinking);
        double attention=(1-.86*attend)*(1-.53*listening)*(1-.42*speech)*(1-.8*Pat-.65*Cheek);
        tx=Limit(tx*attention+.39*Cheek*cheekSide+.29*stroke);
        ty=Limit(ty*attention+.31*Cheek+.27*Pat-.2*attend+.29*bowHead-.08*speech);
        double shake=Unit((time-shakeStart)/1.2);
        if(shake<1) {
            double weight=Math.Sin(Math.PI*shake);
            tx+=(-Math.Sin(2*Math.PI*shake)-tx)*weight;
            ty+=(.18-ty)*weight;
        }
        if(Preview!=null) {
            double blend=Unit(Pat+Cheek);
            tx=Preview[0]*(1-blend)+tx*blend;
            ty=Preview[1]*(1-blend)+ty*blend;
        }
        double quick = 1-Math.Exp(-dt*21);
        GazeX += (tx-GazeX)*quick;
        GazeY += (ty-GazeY)*quick;
        double lip=1-Math.Exp(-dt*29);
        double height=vowel=='i' ? .4 : vowel=='u' ? .53 : vowel=='e' ? .74 : vowel=='o' ? .91 : vowel=='n' ? .08 : 1;
        double width=vowel=='i' ? 1.18 : vowel=='u' ? .55 : vowel=='e' ? 1.09 : vowel=='o' ? .72 : 1;
        Mouth += (Unit(voice)*height-Mouth)*lip;
        jaw+=(Mouth-jaw)*(1-Math.Exp(-dt*13));
        LipWidth += (width-LipWidth)*lip;
        Round += ((vowel=='u'||vowel=='o' ? 1 : 0)-Round)*lip;
        double blink = (time-nextBlink);
        if (blink > .23) nextBlink = time+2.35+random.NextDouble()*3.1;
        double lid = blink < 0 ? 1 : blink < .09 ? 1-Smooth(blink/.09) : Smooth((blink-.115)/.115);
        double relax=Smooth(touch/.21)*Smooth((.97-touch)/.31);
        Open = lid*(1-relax)*(1-.32*bowHead)*(1-.17*Happy-.19*Shy-.26*Sad-.12*Worried-.12*Thinking-.13*Cheek);
        double angle=.115*Thinking-.092*Shy+.078*Worried-.042*Sad+.025*Happy+.009*sway
             + .078*listening-.067*Pat-.09*Cheek*cheekSide+.043*smile+.065*stroke+.024*speech*sway;
        dip+=(16*bowHead+5*Pat-dip)*(1-Math.Exp(-dt*12));
        // A bounded substep keeps the damped springs stable after window drags.
        int steps = Math.Max(1,(int)Math.Ceiling(dt*120));
        for(int i=0;i<steps;i++) {
            double h=dt/steps;
            bool live=Preview==null;
            head.Move(live ? tx+.014*sway : tx, 7.6, .95, h);
            nod.Move(live ? ty+.27*Sad+.16*Shy-.26*Shock-.12*Happy+.06*sway+gesture
                +.48*bowHead+.09*listening+.19*accent : ty, 10, .82, h);
            tilt.Move(live ? angle/.19 : Preview[2]*(1-Pat-Cheek)+angle/.19*(Pat+Cheek), 10,.87,h);
            roll=.19*Limit(tilt.x);
            chest.Move(live ? .54*head.x : Preview[3],live ? .38*nod.x+.14*accent : Preview[4],
                       live ? .34*tilt.x+.12*head.x : Preview[5],7.6,h);
            waist.Move(live ? .44*chest.X : Preview[6],live ? .48*chest.Y : Preview[7],
                       live ? .51*chest.Z-.032*sway : Preview[8],5.8,h);
            pullX.Move(held>=4?pull:0,held>=4?24:11,held>=4 ? .9 : .39,h);
            pullY.Move(held>=4?lift:0,held>=4?24:13,held>=4 ? .9 : .45,h);
            double drive = head.x + 3.2*roll + .19*nod.x;
            left.Move(drive+.08*sway, 7.6, .41, h);
            right.Move(drive-.08*sway, 8.5, .42, h);
            leftEnd.Move(left.x, 9, .43, h);
            rightEnd.Move(right.x, 10, .47, h);
            bow.Move(head.x+.45*nod.x, 11, .50, h);
            tip.Move(head.x - .8*nod.x + 4*roll + .1*sway, 13, .32, h);
        }
        HeadPose(Limit(head.x),Limit(nod.x));
        waist.Prepare(.115);
        chest.Prepare(.155);
        neck=waist.Offset(0,916,1540,118)+chest.Offset(0,916,1240,116);
        baseSwing = head.x + 3.2*roll + .19*nod.x;
        curl = tip.x-head.x+.8*nod.x-4*roll+.09*sway;
    }

    // Project a curved face around the neck. Side locks share its root transform,
    // while the distal braid and the loose curl lag behind the rotation.
    public Point Project(double x, double y, int layer, bool bound=false) {
        double dx=x-559, dy=y-618;
        // Carry the collar and braids with the shoulders, anchoring the base of the coat.
        double upper=Smooth((1600-y)/660);
        Vector body=neck;
        if(y>812) {
            double curvature=Unit(1-dx*dx/175000);
            Vector torso=waist.Offset(dx,y,1540,118*curvature)*Smooth((1600-y)/255)
                +chest.Offset(dx,y,1240,curvature*(layer==2?134:116))*Smooth((1400-y)/255);
            body+=(torso-neck)*Smooth((y-812)/178);
        }
        x+=body.X;
        y+=body.Y+upper*dip*.44;
        if(layer<=2) {
            // Let the top of the neck follow the jaw, fading to zero at the collar.
            double shift=layer==1 ? (Yaw*42-roll*55)*Smooth((927-y)/93)*Smooth((220-Math.Abs(dx))/125)
                : 16*Limit(bow.x-head.x-.45*nod.x)*Smooth((y-985)/158);
            return new Point(x+shift, y + (layer==2 ? 2*Math.Sin(time*2.92) : 0));
        }
        // Keep the ring profiles attached to the breathing head, not the canvas.
        dy+=18*Breath;
        double lower=Smooth((dy-20)/140);
        double sideHair=Smooth((Math.Abs(dx)-125+lower*86)/182);
        double front=(1-sideHair)*Smooth((dy+390)/265);
        double nose=Smooth((67-Math.Abs(dx-17))/52)*Smooth((70-Math.Abs(dy-89))/60);
        double chin=Smooth((dy-105)/135);
        // The near orbit moves as one piece. On the far side the face recedes
        // behind the bridge. Blend both profiles quadratically through center.
        double u=dx-7, r=Math.Abs(u);
        double near=106*Smooth((337-r)/172)*(1-.37*lower*Smooth((r-42)/150));
        double far=Math.Max(0,106-.276*r*r/(r+30)-23*Smooth((r-156)/176)-12*lower*Smooth(r/140));
        double mix=.5+.5*Yaw*Math.Sign(u);
        double surface=near+(far-near)*mix;
        double crown=.14+.86*Smooth((dy+395)/280);
        double baseTurn=Smooth((dy-148)/147);
        double px=dx+Yaw*(surface*crown+17*nose-23*baseTurn*front);
        px-=Yaw*Yaw*u*lower*.096*Smooth((150-r)/85);
        // Pitch falls off more gently across the cheeks to keep the jaw round.
        double py=dy*Math.Cos(pitch)+(58+front*(2-front)*(144-38*chin)+17*nose)*Math.Sin(pitch);
        px+=front*chin*chinX;
        py+=front*chin*chinY;
        double bangs=Smooth((-dy-21)/84)*Smooth((dy+361)/160);
        px+=front*bangs*(fringeX+9*Limit(tip.x-head.x+.8*nod.x-4*roll));
        double rx=px*Math.Cos(roll)-(py-140)*Math.Sin(roll);
        double ry=140+(py-140)*Math.Cos(roll)+px*Math.Sin(roll);
        // Only the side locks start anchoring above the jaw.
        double root=Smooth((387-dy)/(159+150*sideHair));
        x += root*(rx-dx);
        y += root*(ry-dy-9*Shock+4*Sad+dip*.56);
        return Detail(x,y,dx,dy,layer,bound);
    }

    // Angle, gaze, breathing and strand binding have already run in Core.
    public Point Overlay(Point p,double x,double y,int layer) {
        if(layer==2) p.X+=16*Limit(bow.x-head.x-.45*nod.x)*Smooth((y-985)/158);
        if(layer<3) return p;
        p.Y+=Smooth((1600-y)/660)*dip*.44+Smooth((1005-y)/240)*(-9*Shock+4*Sad+dip*.56);
        return Detail(p.X,p.Y,x-559,y-618,layer,true);
    }

    Point Detail(double x,double y,double dx,double dy,int layer,bool bound) {
        if(layer==3 || layer==7)
            y+=jaw*7*Smooth((dy-80)/145)*Smooth((158-Math.Abs(dx))/85);
        if(layer>=3 && layer<=5) {
            double s = Smooth((dy-78)/490), side=dx<0 ? -1 : 1;
            if(layer==3) s*=Smooth((Math.Abs(dx)-76)/100);
            double drift = 30*Limit((dx<0 ? left.x : right.x)-baseSwing);
            double swing = s*(drift+5*side*Math.Sin(time*1.46));
            if(!bound) swing+=Smooth((dy-480)/175)*23*Hair(layer);
            x += swing;
            y -= swing*swing/870;
        }
        if(layer==6 && !bound) {
            double bend=45*Hair(layer)*Smooth((264-(dy+618))/158);
            x += bend;
            y += bend*(dx-20)/235;
        }
        if(layer==strand && layer>=4) {
            double end=layer==6 ? Smooth((dy+350)/-127) : Smooth((dy-368)/231);
            x+=end*pullX.x*(layer==6?27:46);
            y+=end*(pullY.x*(layer==6?28:43)-13*pullX.x*pullX.x);
        }
        if(layer>=8) {
            x += Shock*.07*(dx-(dx<0 ? -89 : 102));
            y += Shock*.17*(dy-8) - 3*Happy + (dx<0 ? 5 : -5)*Thinking;
        }
        // Local motion of brows and smile corners stays within the face mesh.
        if(layer==3) {
            double press=Cheek*Smooth(1-Math.Abs(dx-cheekSide*139)/96)*Smooth(1-Math.Abs(dy-87)/69);
            x-=press*cheekSide*14;
            y-=press*8;
            double brow = Unit(1-Math.Abs(dy+110)/55)*Unit(1-Math.Abs(Math.Abs(dx)-100)/88);
            y += brow*((Math.Abs(dx)-92)*(.36*(Sad+Worried)+.20*Shy)-16*Shock-6*Happy-5*accent+(dx<0 ? 11 : -10)*Thinking);
            double lip = Unit(1-Math.Abs(dy-146)/30)*Unit(1-Math.Abs(Math.Abs(dx-8)-28)/27);
            y -= lip*Happy*9;
        }
        return new Point(x,y);
    }

    // Compute the RMS of a short PCM window, respecting non-audio WAV chunks.
    public static double[] Envelope(byte[] wav) {
        string ignored;
        return Envelope(wav,out ignored);
    }
    public static double[] Envelope(byte[] wav, out string vowels) {
        vowels="";
        if(wav.Length<44 || BitConverter.ToInt16(wav,20)!=1 || BitConverter.ToInt16(wav,34)!=16)
            return null;
        int rate=BitConverter.ToInt32(wav,28);
        int size=(rate/30)&~1;
        if(size<2) return null;
        for(int i=12;i<=wav.Length-8;) {
            uint len=BitConverter.ToUInt32(wav,i+4);
            if(wav[i]=='d' && wav[i+1]=='a' && wav[i+2]=='t' && wav[i+3]=='a') {
                int start=i+8, stop=start+(int)Math.Min(len,(uint)(wav.Length-start));
                var levels=new double[(stop-start)/size+1];
                for(int k=0;k<levels.Length;k++) {
                    double power=0;
                    int from=start+k*size, to=Math.Min(stop-1,from+size);
                    for(int j=from;j<to;j+=2) {
                        double sample=BitConverter.ToInt16(wav,j);
                        power += sample*sample;
                    }
                    levels[k]=Unit((Math.Sqrt(power*2/size)-120)/4100);
                }
                int tag=stop+(int)(len&1);
                if(tag<=wav.Length-8 && BitConverter.ToUInt32(wav,tag)==0x6c776f76) { // vowl
                    int count=BitConverter.ToInt32(wav,tag+4);
                    if(count>0 && count<=wav.Length-tag-8 && count<=levels.Length+8)
                        vowels=System.Text.Encoding.ASCII.GetString(wav,tag+8,count);
                }
                return levels;
            }
            if(len>wav.Length-i-8) return null;
            i+=8+(int)len+((int)len&1);
        }
        return null;
    }
}
