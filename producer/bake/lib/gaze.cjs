const C=require('./pose-codec.cjs'),{pbo}=require('./formats.cjs');
const config=require('./motion-config.json');
const game=require('./game-data.cjs').animationsFile(process.env.BELLUM_POSE_GAME);
const archive=pbo(game).files,cache=new Map();
function clip(name){
 if(cache.has(name))return cache.get(name);
 const attrs=config[name]||{};
 const file=(attrs.file||'').toLowerCase().replaceAll('\\','/').replace(/^a3\/anims_f\/data\//,'');
 const bytes=archive.get(file);let result;
 if(bytes?.subarray(0,4).toString()==='BMTR'){try{result={...C.decode(bytes),duration:attrs.speed<0?-attrs.speed:1/attrs.speed,loop:!!attrs.looped};}catch(e){console.warn('Using original playback for '+name+': '+e.message);}}
 cache.set(name,result);return result;
}
const idle=clip('amovpercmstpsraswrfldnon'),axis=C.rot(C.inv(C.absolutePose(idle.frames[0])(C.gun)[0]),[0,-1,0]);
function lower(rows,t,read){let a=0,b=rows.length;while(a<b){const m=(a+b)>>1;if(read(rows[m])<=t)a=m+1;else b=m;}return a-1;}
const sat=x=>Math.max(0,Math.min(1,x)),ease=x=>{x=sat(x);return x*x*(3-2*x);};
function track(source){
 const segments=[];
 for(const [t,v] of source.states){
  const name=String(v[4]||'').toLowerCase(),gesture=(v[24]||'').toLowerCase();
  const use=v[0]&&!v[5]&&v[10]<0&&/^(amov|aidl|aadj)/.test(name)&&clip(name);
  if(!segments.length||segments.at(-1).name!==name||!!segments.at(-1).use!==!!use)segments.push({t,name,use,knots:[]});
 }
 for(const r of source.poses){const s=lower(segments,r[1],a=>a.t);if(s>=0&&r[8]?.[0]>=0)segments[s].knots.push(r);}
 function pose(s,t){
  const a=s.use,knots=s.knots;let k=lower(knots,t,r=>r[1]),ph=a.duration>.05?(t-s.t)/(1000*a.duration):0;
  if(a.duration>.05&&knots.length){const l=knots[Math.max(0,k)],r=knots[Math.min(knots.length-1,k+1)];ph=l[8][0];let delta=r[8][0]-ph;
   if(l===r)ph+=(t-l[1])/(1000*a.duration)*l[8][2];else{if(a.loop&&delta<-.5)delta+=1;ph+=delta*sat((t-l[1])/(r[1]-l[1]));}
  }
  ph=a.loop?(ph%1+1)%1:sat(ph);return C.sample(a,ph);
 }
 function calculate(t){
  const idx=lower(segments,t,s=>s.t),i=lower(source.poses,t,r=>r[1]);if(idx<0||i<0)return;
  const s=segments[idx],l=source.poses[i],r=source.poses[Math.min(i+1,source.poses.length-1)];
  if(!s.use||t>source.poses.at(-1)[1]+100)return;
  function blend(j,depth){
   const cur=segments[j];let body=pose(cur,t);
   if(j>0&&depth<5&&segments[j-1].use){
    const prev=segments[j-1],age=t-cur.t,span=(prev.name.includes('_amov')||cur.name.includes('_amov'))?320:245;
    if(age<span)body=C.mix(blend(j-1,depth+1),body,ease(age/span));
   }
   return body;
  }
  const f=r[1]-l[1]>2000||r[1]===l[1]?0:sat((t-l[1])/(r[1]-l[1])),v=l[9].map((x,k)=>x+f*(r[9][k]-x));
  const body=blend(idx,0);
 
  const raised=j=>/s(ras|opt)wrfl/.test(segments[j].name)?1:0;
  const factor=idx&&segments[idx-1].use?raised(idx-1)+(raised(idx)-raised(idx-1))*ease((t-s.t)/245):raised(idx);
  let result=body;
  if(factor && Math.hypot(...v)>=.5){
   const aimed=C.bend(body,Math.atan2(v[2],Math.hypot(v[0],v[1])),axis);
   result=factor>=1?aimed:C.mix(body,aimed,factor);
  }
  if(!l[7]||!r[7])return result;
  const eye=l[7].map((x,k)=>x+f*(r[7][k]-x)),forward=l[4].map((x,k)=>x+f*(r[4][k]-x));
  const up=l[5].map((x,k)=>x+f*(r[5][k]-x)),len=Math.hypot(...forward);
  if(Math.hypot(...eye)<.5 || len<.5)return result;
  const dot=(a,b)=>a.reduce((s,v,i)=>s+v*b[i],0);
  const cross=(a,b)=>[a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0]];
  const front=forward.map(x=>x/len),side=cross(front,up),width=Math.hypot(...side);
  if(width<.5)return result;
  const right=side.map(x=>x/width),vertical=cross(right,front);
  const x=dot(eye,right),y=dot(eye,front),z=dot(eye,vertical);
  return require('./head-axis.cjs').aimHead(result,Math.max(-1.43,Math.min(1.43,Math.atan2(x,y))),Math.max(-1.1,Math.min(1.1,Math.atan2(z,Math.hypot(x,y)))));

 }
 return {calculate,segments};
}
module.exports={track,clip};
