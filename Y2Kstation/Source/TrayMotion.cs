using System;

namespace Y2Kstation {
// Analytic critically damped spring: continuous position/velocity on repeat or reversal.
public sealed class TrayMotion {
 public double Offset {get;private set;}
 public double Velocity {get;private set;}
 public bool Active {get{return Offset!=0||Velocity!=0;}}
 public void Move(double steps){Offset+=steps;}
 public void Reset(){Offset=0;Velocity=0;}
 public void Advance(double seconds){
  if(seconds<=0||!Active)return;
  const double frequency=20;
  double decay=Math.Exp(-frequency*seconds),slope=Velocity+frequency*Offset;
  double next=(Offset+slope*seconds)*decay;
  Velocity=(Velocity-frequency*slope*seconds)*decay;Offset=next;
  if(Math.Abs(Offset)<.002&&Math.Abs(Velocity)<.025)Reset();
 }
}
}
