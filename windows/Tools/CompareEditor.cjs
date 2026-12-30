// node windows/Tools/CompareEditor.cjs [caption.png] [motion.png] [left,top,right,bottom]
// Observe.ps1 saves GetWindowRect. Pass 0,0,0,0 for client-only captures.
'use strict';
const fs = require('node:fs'), path = require('node:path');
const {execFileSync} = require('node:child_process');
const root = path.resolve(__dirname, '../..');
const out = path.join(root, 'dist/验证/v1.0 界面对照');
const [caption = path.join(root,'.tools/v1caption.png'), motion = path.join(root,'.tools/motion1.png'),
    edges = '9,0,9,9'] = process.argv.slice(2);
const inset = edges.split(',').map(Number);
if (inset.length !== 4 || inset.some(n => !Number.isInteger(n) || n < 0)) throw Error('请按左、上、右、下提供边宽');
const [left,top,right,bottom] = inset;
fs.mkdirSync(out, {recursive:true});

function original(file, name) {
    const bytes = fs.readFileSync(file);
    if (bytes.toString('ascii', 1, 4) !== 'PNG') throw Error('需要 PNG 截图 ' + file);
    fs.writeFileSync(path.join(out, name), bytes);
    return {name, w:bytes.readUInt32BE(16), h:bytes.readUInt32BE(20)};
}
function decode(img, filter, w, h) {
    const data = execFileSync(process.env.FFMPEG || 'ffmpeg', ['-v','error','-nostdin','-i',path.join(out,img.name),
        '-vf', filter, '-frames:v','1','-pix_fmt','rgba','-f','rawvideo','pipe:1'], {maxBuffer: w*h*4 + 4096});
    if (data.length !== w*h*4) throw Error('解码尺寸不符 ' + img.name);
    return data;
}
function measure(ref, win, w, x1,y1,x2,y2) {
    let sum=0, mismatch=0, count=0;
    for (let y=y1; y<y2; y++) for(let x=x1; x<x2; x++) {
        const i=(y*w+x)*4;
        if (ref[i+3]!==255 || win[i+3]!==255) continue;
        const r=Math.abs(ref[i]-win[i]), g=Math.abs(ref[i+1]-win[i+1]), b=Math.abs(ref[i+2]-win[i+2]);
        sum+=r+g+b;
        if (Math.max(r,g,b)>24) mismatch++;
        count++;
    }
    if(!count) throw Error('无可比较的不透明像素');
    return {count, mismatch, mae: +(sum/(count*3)).toFixed(2), percent: +(100*mismatch/count).toFixed(2)};
}

// Long gray rules must be darker than both neighboring backgrounds. For the preview
// and film strip use sustained coverage by non-white pixels, away from rounded corners.
const guides = [
    ['顶栏下沿','Y',.035,.071,.06,.94],
    ['导航右沿','X',.025,.055,.10,.64],
    ['左栏右沿','X',.21,.24,.11,.63],
    ['右栏左沿','X',.78,.82,.11,.63],
    ['时间线上沿','Y',.65,.71,.05,.95],
    ['预览左沿','X',.231,.27,.16,.50,1],
    ['预览右沿','X',.75,.785,.16,.50,-1],
    ['预览上沿','Y',.064,.117,.31,.72,1],
    ['预览下沿','Y',.50,.585,.31,.72,-1],
    ['画面轨上沿','Y',.788,.845,.12,.97,1],
    ['画面轨下沿','Y',.85,.93,.12,.97,-1],
];
function locate(buf,w,h,[,axis,start,end,from,to,direction]) {
    const vertical = axis==='X', n = vertical?w:h, m = vertical?h:w;
    const a = Math.round(from*m), b = Math.round(to*m);
    function gray(x,y) {
        const i = 4*(vertical?y*w+x:x*w+y);
        return (buf[i]+buf[i+1]+buf[i+2])/3;
    }
    const scores=[];
    for(let x=Math.round(start*n); x<Math.round(end*n); x++) {
        let score=0;
        for(let y=a;y<b;y++) {
            const v=gray(x,y);
            score+=direction ? +(v<210) : Math.max(0,Math.min(22,gray(x-3,y)-v,gray(x+3,y)-v));
        }
        scores.push([x,score/(b-a)]);
    }
    if(direction) {
        if(direction<0) scores.reverse();
        const i=scores.findIndex(([,v],i)=>v>.6 && scores[i+1]?.[1]>.6 && scores[i+2]?.[1]>.6);
        if(i<=0) return null;
        return scores[i][0]+(direction<0?1:0);
    }
    const [position,strength]=scores.sort((a,b)=>b[1]-a[1])[0];
    return strength>=2 ? position : null;
}
function audit(id, label, time, capture) {
    const mac=original(path.join(root,'docs/images',id+'.png'),id+'-mac.png');
    const pc=original(capture,id+'-win.png');
    const w=pc.w-left-right, h=pc.h-top-bottom;
    if(w<600 || h<400) throw Error('客户区太小');
    const ref=decode(mac,'scale='+w+':'+h+':flags=area',w,h);
    const win=decode(pc,'crop='+[w,h,left,top].join(':'),w,h);
    const lines=guides.map(g=>{
        const r=locate(ref,w,h,g), p=locate(win,w,h,g);
        return {name:g[0],axis:g[1],mac:r,win:p,delta:r===null||p===null?null:p-r};
    });
    const full=measure(ref,win,w,0,0,w,h);
    const [header,,shelf,inspector,timeline]=lines.map(l=>l.mac);
    const zones = [header,shelf,inspector,timeline].includes(null) ? [] : [
        ['顶栏',0,0,w,header],['左栏',0,header,shelf,timeline],
        ['预览与控制',shelf,header,inspector,timeline],['右栏',inspector,header,w,timeline],
        ['时间线',0,timeline,w,h]
    ].map(([name,...bounds])=>({name,bounds,...measure(ref,win,w,...bounds)}));
    console.log(label,w,h,full);
    console.table(lines);
    return {label,time,mac,pc,w,h,left,top,right,bottom,full,lines,zones};
}
const data=[audit('editor','字幕','2.82',caption),audit('motion','动效','1.08',motion)];
fs.writeFileSync(path.join(out,'metrics.json'),JSON.stringify(data,null,2));
const html=`<!doctype html>
<html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>DogSC · 编辑器界面对照</title>
<style>
*{box-sizing:border-box}
body{margin:0;background:#f4f6fa;color:#172135;font:14px/1.6 "Segoe UI","Microsoft YaHei",sans-serif;font-variant-numeric:tabular-nums}
main{max-width:1510px;margin:auto;padding:28px 4vw 56px}
header,.flex,nav,.links{display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap}
header{margin-bottom:20px}h1,h2,p{margin:0}h1{font-size:24px;letter-spacing:-.5px}h2{font-size:17px}
.brand{font-size:12px;font-weight:700;color:#3165c6;letter-spacing:1.5px;margin-bottom:4px}
nav{background:#e5eaf3;padding:4px;border-radius:12px;gap:4px}
button{font:inherit;border:0;border-radius:8px;padding:7px 20px;cursor:pointer;background:transparent;color:#485971}
button:hover{background:white}button[aria-pressed=true]{color:white;background:#215cc9;box-shadow:0 2px 5px #1d43872b}
article,section{border:1px solid #dde3ef;background:#fff;border-radius:17px;padding:18px;box-shadow:0 4px 18px #172b5005}
.links{gap:16px;font-size:13px}a{color:#2456ab;text-decoration:none}a:hover{text-decoration:underline}
.dot{display:inline-block;width:8px;height:8px;background:#7456b4;border-radius:50%;margin-right:8px}.win{background:#1266d7}
.strip{display:flex;gap:22px;flex-wrap:wrap;align-items:center}.hint,p{font-size:13px;color:#65758b}
#frame{position:relative;overflow:hidden;isolation:isolate;margin:14px auto;border-radius:9px;outline:1px solid #d6dde8;background:white;--split:50%}
#frame img{display:block;position:absolute;inset:0;width:100%;height:100%;pointer-events:none;user-select:none}
#clip{position:absolute;inset:0;overflow:hidden;clip-path:inset(0 0 0 var(--split))}
#handle{position:absolute;left:var(--split);top:0;bottom:0;width:2px;background:#2364da;box-shadow:0 0 0 1px #fff9;transform:translateX(-50%)}
#handle:after{content:'‹  ›';white-space:pre;position:absolute;top:48%;left:50%;transform:translate(-50%,-50%);border:2px solid white;box-shadow:0 3px 10px #13233d44;background:#1e60d0;color:white;border-radius:50%;width:38px;text-align:center;font:700 21px/38px Arial}
#slider{position:absolute;inset:0;width:100%;height:100%;margin:0;opacity:0;cursor:ew-resize;touch-action:pan-y}
#frame:focus-within{outline:2px solid #316bda}
.actions button{padding:4px 12px;font-size:13px;background:#f0f4fa;color:#2456ab}
.grid{display:grid;grid-template-columns:1fr 1fr;gap:16px;margin-top:16px}
section{padding:22px}section p{margin-top:9px}table{width:100%;font-size:13px;border-collapse:collapse;text-align:right;margin-top:14px}
th,td{padding:8px 4px;border-bottom:1px solid #eef1f5}th{font-weight:500;color:#647488}td:first-child,th:first-child{text-align:left}
.stats{display:flex;flex-wrap:wrap;gap:14px 36px;margin:14px 0}.stats span{display:block;color:#63738a;font-size:12px}
.stats b{font-size:24px;letter-spacing:-.6px;color:#1b55af}.shift{color:#aa511c;font-weight:600}
footer{margin-top:16px;color:#64748b;font-size:13px}
@media(max-width:820px){.grid{grid-template-columns:1fr}main{padding:16px 10px}article,section{padding:12px}.strip{gap:8px}h1{font-size:20px}.hint{font-size:12px}}
</style>
<main>
<header><div><div class="brand">DOGSC &nbsp; / &nbsp; WINDOWS 1.0</div><h1>编辑器界面对照</h1></div>
<nav aria-label="场景"><button id="caption">字幕 · 2.82 秒</button><button id="motion">动效 · 1.08 秒</button></nav></header>
<article>
<div class="flex"><div class="strip"><strong><i class="dot"></i>左侧 &nbsp; Mac 原版</strong><strong><i class="dot win"></i>右侧 &nbsp; Windows 实测</strong></div>
<div class="actions"><button data-split="100">只看原版</button> <button data-split="50">居中</button> <button data-split="0">只看实测</button></div></div>
<div id="frame"><img id="mac" alt="Mac 编辑器原版"><div id="clip"><img id="pc" alt="Windows 编辑器实测"></div><div id="handle"></div><input type="range" min="0" max="100" step="0.1" value="50" id="slider" aria-label="调整原版与实测的分界线"></div>
<div class="flex"><p>拖动分界线，或用左右方向键逐步对照。</p><div class="links"><a id="source" target="_blank" rel="noopener">原版截图 ↗</a><a id="capture" target="_blank" rel="noopener">实测截图 ↗</a><a href="metrics.json" download>下载测量数据 ↓</a></div></div>
</article>
<div class="grid" aria-live="polite">
<section><h2>像素差异</h2><div class="stats" id="stats"></div>
<p>MAE 是红、绿、蓝三个通道绝对差的平均值，范围 0 至 255。任一通道差值超过 24 的像素计入 mismatch。两项数值越小，截图颜色越接近。</p>
<table><thead><tr><th>按原版划分</th><th>MAE</th><th>超阈值像素</th><th>占比</th></tr></thead><tbody id="zones"></tbody></table>
<p id="size"></p>
<p>渲染字体、控件、视频帧与背景的差异均参与计算。像素指标仅描述这两张静态截图，无法衡量交互及功能完整度。</p>
</section>
<section><h2>关键边界 <span class="hint"> &nbsp; 单位为像素</span></h2>
<p>左上角为原点，X 向右增大，Y 向下增大。偏移量取实测值减去原版值。</p>
<table><thead><tr><th>位置</th><th>方向</th><th>Mac</th><th>Windows</th><th>偏移</th></tr></thead><tbody id="lines"></tbody></table>
<p>分隔线按局部灰度对比定位。预览与画面轨按连续三行或三列中深色像素覆盖率超过 60% 估算，右沿和下沿取区间终点。未识别时显示横线。</p>
</section></div>
<footer>本页可离线查看。复制整个文件夹即可保留原始截图、测量数据与滑动对照。</footer>
</main>
<script>
const scenes=${JSON.stringify(data)};
const el=id=>document.getElementById(id);
function split(v){
  el('slider').value=v;
  el('frame').style.setProperty('--split',v+'%');
  el('handle').hidden=+v===0||+v===100;
}
function show(index){
  const d=scenes[index], s=d.full;
  ['caption','motion'].forEach((id,i)=>el(id).setAttribute('aria-pressed',i===index));
  el('frame').style.aspectRatio=d.w+'/'+d.h;
  el('mac').src=el('source').href=d.mac.name;
  el('pc').src=el('capture').href=d.pc.name;
  Object.assign(el('pc').style,{left:-100*d.left/d.w+'%',top:-100*d.top/d.h+'%',width:100*d.pc.w/d.w+'%',height:100*d.pc.h/d.h+'%'});
  const count=n=>n.toLocaleString('zh-CN');
  const stat=(t,v)=>'<div><span>'+t+'</span><b>'+v+'</b></div>';
  el('stats').innerHTML=stat('平均绝对差 MAE',s.mae.toFixed(2))+stat('超阈值占比 mismatch',s.percent.toFixed(2)+'%')+stat('参与比较的像素',count(s.count));
  const row=values=>'<tr>'+values.map(v=>'<td>'+(v??'—')+'</td>').join('')+'</tr>';
  el('zones').innerHTML=d.zones.map(z=>row([z.name,z.mae.toFixed(2),count(z.mismatch),z.percent.toFixed(2)+'%'])).join('');
  el('lines').innerHTML=d.lines.map(l=>row([l.name,l.axis,l.mac,l.win,l.delta===null?null:'<span class="'+(Math.abs(l.delta)>3?'shift':'')+'">'+(l.delta>0?'+':'')+l.delta+'</span>'])).join('');
  el('size').textContent='Windows 截图为 '+d.pc.w+' × '+d.pc.h+'，左、上、右、下分别剔除 '+[d.left,d.top,d.right,d.bottom].join('、')+' 像素。Mac 原图为 '+d.mac.w+' × '+d.mac.h+'，用 FFmpeg 面积采样缩放至客户区 '+d.w+' × '+d.h+'，只比较双方都完全不透明的像素。';
  split(50);
}
el('slider').oninput=e=>split(e.target.value);
document.querySelectorAll('[data-split]').forEach(b=>b.onclick=()=>split(b.dataset.split));
el('caption').onclick=()=>show(0);
el('motion').onclick=()=>show(1);
show(0);
</script></html>`;
fs.writeFileSync(path.join(out,'index.html'),html);
console.log(path.join(out,'index.html'));
