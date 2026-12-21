using System;
using System.Windows;

sealed class Motion {
    sealed class Spring {
        public double x, speed;
        public void Move(double target, double frequency, double damping, double dt) {
            speed += ((target - x) * frequency - 2 * damping * speed) * frequency * dt;
            x += speed * dt;
        }
    }
    readonly Spring head = new Spring(), nod = new Spring(), tip = new Spring();
    readonly Spring left = new Spring(), right = new Spring(), ends = new Spring();
    readonly Random random = new Random(37);
    double time, nextBlink=2.6, turn, roll, pitch, baseSwing, endSwing, curl;
    double gestureStart=-1;
    string previousMood="neutral";
    public double GazeX, GazeY, Breath, Open=1, Mouth, Happy, Shy, Worried, Sad, Shock, Thinking;
    public double Blush { get { return Shy + .24 * Happy; } }
    static double Limit(double n) { return Math.Max(-1, Math.Min(n, 1)); }
    static double Unit(double n) { return Math.Max(0, Math.Min(n, 1)); }
    static double Smooth(double n) { n = Unit(n); return n*n*(3-2*n); }

    public void Step(double dt, double x, double y, string mood, double strength, double voice) {
        dt = Math.Min(.1, Math.Max(0,dt));
        time += dt;
        double a = 1 - Math.Exp(-dt*7), target = Math.Sqrt(Unit(strength));
        if(mood!=previousMood) { previousMood=mood; gestureStart=time; }
        // One gentle nod on a change of expression. Keep the existing head and hair springs.
        double progress=Unit((time-gestureStart)/.75);
        double gesture=Math.Pow(Math.Sin(progress*Math.PI),2)*target*
            (mood=="worried" || mood=="sad" ? .34 : mood=="happy" ? .23 : mood=="shy" ? .28 : 0);
        Happy += ((mood=="happy" ? target : 0)-Happy)*a;
        Shy += ((mood=="shy" ? target : 0)-Shy)*a;
        Worried += ((mood=="worried" ? target : 0)-Worried)*a;
        Sad += ((mood=="sad" ? target : 0)-Sad)*a;
        Shock += ((mood=="surprised" ? target : 0)-Shock)*a;
        Thinking += ((mood=="thinking" ? target : 0)-Thinking)*a;
        double sway = Math.Sin(time*1.46);
        Breath = .5 - .48*Math.Cos(time*1.46);
        double tx = Limit(x*(1-.55*Shy-.45*Thinking) - .52*Shy + .56*Thinking);
        double ty = Limit(y*(1-.58*(Sad+Shy+Thinking)) + .66*Shy + .58*Sad - .56*Thinking);
        double quick = 1-Math.Exp(-dt*21);
        GazeX += (tx-GazeX)*quick;
        GazeY += (ty-GazeY)*quick;
        Mouth += (Unit(voice)-Mouth)*(1-Math.Exp(-dt*17));
        double blink = (time-nextBlink);
        if (blink > .23) nextBlink = time+2.35+random.NextDouble()*3.1;
        double lid = blink < 0 ? 1 : blink < .09 ? 1-Smooth(blink/.09) : Smooth((blink-.115)/.115);
        Open = lid * (1 - .17*Happy - .19*Shy - .26*Sad - .12*Worried - .12*Thinking);
        roll = .115*Thinking-.092*Shy+.078*Worried-.042*Sad+.025*Happy+.009*sway;
        // A bounded substep keeps the damped springs stable after window drags.
        int steps = Math.Max(1,(int)Math.Ceiling(dt*120));
        for(int i=0;i<steps;i++) {
            double h=dt/steps;
            head.Move(tx+.032*sway, 9, .90, h);
            nod.Move(ty+.27*Sad+.16*Shy-.26*Shock-.12*Happy+.06*sway+gesture, 10, .82, h);
            double drive = head.x + 3.2*roll + .19*nod.x;
            left.Move(drive+.08*sway, 7.6, .41, h);
            right.Move(drive-.08*sway, 8.5, .42, h);
            ends.Move(.5*(left.x+right.x), 9, .53, h);
            tip.Move(head.x - .8*nod.x + 4*roll + .1*sway, 13, .32, h);
        }
        turn = .30*Limit(head.x);
        pitch = .175*Limit(nod.x);
        baseSwing = head.x + 3.2*roll + .19*nod.x;
        endSwing = 23*Limit(ends.x-.5*(left.x+right.x));
        curl = 45*Limit(tip.x-head.x+.8*nod.x-4*roll)+4*sway;
    }

    // Project a curved face around the neck. Side locks share its root transform,
    // while the distal braid and the loose curl lag behind the rotation.
    public Point Project(double x, double y, int layer) {
        double dx=x-559, dy=y-618;
        if(layer<=2) {
            double lean=turn*39*Smooth((1595-y)/720);
            return new Point(x+lean, y + (layer==2 ? 2*Math.Sin(time*2.92) : 0));
        }
        double root = Smooth((1005-y)/236);
        double depth = 210*Unit(1-dx*dx/104000)*(.45+.55*Unit(1-dy*dy/154000));
        depth += 36*Unit(1-(dx*dx+(dy-80)*(dy-80))/11000);
        double px = dx*Math.Cos(turn) + depth*Math.Sin(turn);
        double py = dy*Math.Cos(pitch) + (depth*Math.Cos(turn)-dx*Math.Sin(turn))*Math.Sin(pitch);
        double angle=roll+.042*turn;
        double rx=px*Math.Cos(angle)-py*Math.Sin(angle), ry=py*Math.Cos(angle)+px*Math.Sin(angle);
        x += root*(rx-dx+turn*44) + (1-root)*turn*35;
        y += root*(ry-dy-9*Shock+4*Sad);
        if(layer>=3 && layer<=5) {
            double s = Smooth((dy-78)/490), side=dx<0 ? -1 : 1;
            double drift = 30*Limit((dx<0 ? left.x : right.x)-baseSwing);
            double swing = s*(drift+5*side*Math.Sin(time*1.46)) + Smooth((dy-480)/175)*endSwing;
            x += swing;
            y -= swing*swing/870;
        }
        if(layer==6) {
            double bend=Smooth((264-(dy+618))/158);
            x += curl*bend;
            y += curl*bend*(dx-20)/235;
        }
        if(layer>=8) {
            x += Shock*.07*(dx-(dx<0 ? -89 : 102));
            y += Shock*.17*(dy-8) - 3*Happy + (dx<0 ? 5 : -5)*Thinking;
        }
        // Local motion of brows and smile corners stays within the face mesh.
        if(layer==3) {
            double brow = Unit(1-Math.Abs(dy+110)/55)*Unit(1-Math.Abs(Math.Abs(dx)-100)/88);
            y += brow*((Math.Abs(dx)-92)*(.36*(Sad+Worried)+.20*Shy)-16*Shock-6*Happy+(dx<0 ? 11 : -10)*Thinking);
            double lip = Unit(1-Math.Abs(dy-146)/30)*Unit(1-Math.Abs(Math.Abs(dx-8)-28)/27);
            y -= lip*Happy*9;
        }
        return new Point(x,y);
    }

    // Compute the RMS of a short PCM window, respecting non-audio WAV chunks.
    public static double[] Envelope(byte[] wav) {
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
                return levels;
            }
            if(len>wav.Length-i-8) return null;
            i+=8+(int)len+((int)len&1);
        }
        return null;
    }
}
