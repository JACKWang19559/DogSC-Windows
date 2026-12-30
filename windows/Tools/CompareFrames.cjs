/* node windows/Tools/CompareFrames.cjs <reference directory> <report directory>
   Optional developer audit only. No source video is bundled with the application. */
const fs = require("node:fs"), path = require("node:path");
const {spawn, execFileSync:exec} = require("node:child_process");
const [source, dest] = process.argv.slice(2);
fs.mkdirSync(dest, { recursive: true });
const chapter = [[0,"录制"],[4.52,"光标"],[9.96,"背景"],[15.74,"AI 剪辑"],[22,"运镜"],[23.9,"按键声"],[27.08,"3D"],[31,"导出"]];
const refs = ['dogsc-tour','tour-web','ai-inspection','raw','dogsc'];
const metrics={};
for (const key of ['editor','motion']) {
  const file=path.join(source,key+'.png');
  if (!fs.existsSync(file)) continue;
  const image=exec("ffmpeg",["-v","error","-i",file,"-f","rawvideo","-pix_fmt","rgb24","pipe:1"],{maxBuffer:16000000});
  if(image.length!==2340*1530*3)throw Error("Expected 2340×1530 original");
  let colors=new Map();
  for(let i=0;i<image.length;i+=3){
    let c=image.readUIntBE(i,3);colors.set(c,(colors.get(c)||0)+1);
  }
  const line=(x,y,dx,dy,n)=>{
    let prev, spans=[];
    for(let j=0;j<n;j++){
      const c=image.readUIntBE(((y+j*dy)*2340+x+j*dx)*3,3);
      if(c!==prev){spans.push([j,0,c.toString(16).padStart(6,'0')]);prev=c}
      spans.at(-1)[1]++;
    }
    return spans.filter(s=>s[1]>=13)
  }
  metrics[key]={palette:[...colors].sort((a,b)=>b[1]-a[1]).slice(0,18).map(([v,count])=>[v.toString(16).padStart(6,'0'),count]),
    columns:line(0,819,1,0,2340),rows:line(139,0,0,1,1530)};
}
fs.writeFileSync(path.join(dest,'mac.json'),JSON.stringify(metrics,null,2));
async function scan(name){
 const file=path.join(source,name+'.mp4');
 const meta=JSON.parse(exec("ffprobe",["-v","error","-select_streams","v:0","-of","json","-show_entries","stream=width,height,r_frame_rate,nb_frames",file])).streams[0];
 const [n,d]=meta.r_frame_rate.split('/').map(Number);
 const w=480,h=270, len=w*h*3;
 const ff=spawn("ffmpeg",["-nostdin","-v","error","-threads","4","-i",file,"-an","-vf","scale=480:270:flags=area","-fps_mode","passthrough","-f","rawvideo","-pix_fmt","rgb24","pipe:1"],{stdio:["ignore","pipe","inherit"]});
 const exited = new Promise(resolve=>ff.on("close",resolve));
 let previous=null,left=Buffer.alloc(0),frame=0;
 const output=['frame_0_based,time_s,chapter,mean_abs_delta,changed_pct,white_pct,blue_pct,left,top,right,bottom'];
 const rows=[];
 for await(const chunk of ff.stdout){
  left=Buffer.concat([left,chunk]);
  while(left.length>=len){
   const curr=left.subarray(0,len);left=left.subarray(len);
   const t=frame*d/n;
   let sum=0,changes=0,white=0,blue=0,x0=w,y0=h,x1=-1,y1=-1;
   for(let i=0;i<len;i+=3){
    const r=curr[i],g=curr[i+1],b=curr[i+2];
    if(r>=232&&g>=232&&b>=232)white++;
    if(b>153&&b-r>92&&b-g>45&&g-r>18)blue++;
    if(previous){
     let delta=Math.abs(r-previous[i])+Math.abs(g-previous[i+1])+Math.abs(b-previous[i+2]);
     sum+=delta;
     if(delta>54){let x=(i/3)%w,y=Math.floor(i/(3*w));changes++;x0=Math.min(x0,x);y0=Math.min(y0,y);x1=Math.max(x1,x);y1=Math.max(y1,y)}
    }
   }
   const label=name.includes("tour")?chapter.filter(c=>c[0]<=t).at(-1)[1]:name==='ai-inspection'?(t<7.3?'对照画面':'检查口播'):name==="raw"?"原片":"成片";
   const fields=[frame,t.toFixed(6),label,(sum/len).toFixed(4),...[changes,white,blue].map(count=>(count*100/(w*h)).toFixed(4)),...(changes?[x0*4,y0*4,x1*4+3,y1*4+3]:[-1,-1,-1,-1])];
   output.push(fields.join(','));rows.push(fields);frame++;previous=curr;
  }
 }
 if(await exited||left.length||frame!==+meta.nb_frames)throw Error('Incomplete decode '+name+' '+frame);
 fs.writeFileSync(path.join(dest,name+'.csv'),'\uFEFF'+output.join('\r\n')+'\r\n');
 console.log(name,frame,rows.filter(r=>Number(r[3])>20).map(r=>r[0]).slice(0,18));
 return rows;
}
(async()=>{const data={};for(const ref of refs)data[ref]=await scan(ref);
const html='<!DOCTYPE html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>DogSC · 逐帧读数</title><style>body{font:15px/1.6 system-ui;background:#f4f6f9;color:#16191f;margin:4% auto;max-width:1000px;padding:18px}button{font:inherit;border:0;border-radius:8px;padding:7px 16px;margin:0 6px 8px 0;cursor:pointer}button.on{background:#155fc5;color:white}main{padding:22px;background:white;border-radius:18px}canvas,input{display:block;width:100%;accent-color:#155fc5}canvas{height:190px}b{font:600 22px monospace}#v{font-variant-numeric:tabular-nums;color:#365478}p{color:#525869}</style><h1>DogSC  /  官网逐帧读数</h1><p>五个文件均以 60 fps 解码。两个 tour 是同一段演示的不同编码。按 ← → 逐帧，拖动滑杆定位。蓝色曲线是相邻帧变化像素占比，竖线表示章节入口。</p><nav></nav><main><b></b><canvas width=1800 height=380></canvas><input type=range min=0 value=0><p id=v></p><button id=back>← 上一帧</button><button id=next>下一帧 →</button></main><p>每帧按面积缩至 480 × 270 测量，RGB 绝对差之和大于 54 视为变化。变化框已折算至 1920 × 1080，精度为 4 像素。白色与蓝色占比包含视频内容，不能单独用于推断控件边界。原图颜色和几何另按 2340 × 1530 测量。</p><script>const data='+JSON.stringify(data)+';'+String(viewer).replace(/^function viewer\(\)\s*\{/,'').replace(/}\s*$/,'')+'</script></html>';
fs.writeFileSync(path.join(dest,'index.html'),html)})();
function viewer(){
 const el=s=>document.querySelector(s),r=el("input"),ctx=el("canvas").getContext("2d");
 let rows;
 function draw(){
  const i=Number(r.value),a=rows[i];
  el('b').textContent=a[2]+'   /   '+i+' F   ·   '+a[1]+' s';
  el('#v').textContent='变化 '+a[4]+'%　平均色差 '+a[3]+'　白色 '+a[5]+'%　蓝色 '+a[6]+'%　变化框 '+a.slice(7).join(', ');
  ctx.clearRect(0,0,1800,380);ctx.beginPath();ctx.strokeStyle='#155fc5';ctx.lineWidth=2;
  rows.forEach((v,j)=>ctx.lineTo(j*1799/(rows.length-1),368-v[4]*3.56));ctx.stroke();
  rows.forEach((v,j)=>{if(!j||rows[j-1][2]!==v[2]){ctx.fillStyle='#b9bfc5';ctx.fillRect(j*1799/(rows.length-1),10,2,360)}});
  ctx.fillStyle='#ee8044';ctx.fillRect(i*1799/(rows.length-1),6,4,366);
 }
 for(const [k,list] of Object.entries(data)){
  const btn=document.createElement('button');btn.textContent=k+' · '+list.length+' 帧';
  btn.onclick=()=>{document.querySelectorAll('nav button').forEach(b=>b.className='');btn.className='on';rows=list;r.max=rows.length-1;r.value=0;draw()};
  el('nav').appendChild(btn)
 }
 r.oninput=draw;el('#back').onclick=()=>{r.stepDown();draw()};el('#next').onclick=()=>{r.stepUp();draw()};
 document.onkeydown=e=>{if(e.key==='ArrowLeft'||e.key==='ArrowRight'){e.preventDefault();el(e.key==='ArrowLeft'?'#back':'#next').click()}};
 el('nav button').click();
}
