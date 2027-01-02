// Isolated Android emulator and synthetic fixture only. Retain just counts.
const http = require('node:http');
const net = require('node:net');
const fs = require('node:fs');
const [port, ready] = process.argv.slice(2);
if (process.env.GITHUB_ACTIONS !== 'true' || !/^\d+$/.test(port) || !ready) process.exit(1);
const started = Date.now();
const totals = {};
const distinct = new Set();
const host = '127.0.0.1';
// IDs never leave the process. The device test only needs to know whether
// a response was delivered for the same preview it interrupted earlier.
// Pause new small thumbnails for one gesture only. The real server, emulator
// and signed app stay unchanged. Neither image paths nor credentials are logged.
const slow = ready + '.slow';
const blocked = new Set();
const previouslyDelivered = new Set();
const unseenPreview = new Set();
const viewed = new Set();
let armed = false;
function slowCounts(){
  fs.writeFileSync(slow+'.next', JSON.stringify([blocked.size, unseenPreview.size, viewed.size]));
  fs.renameSync(slow+'.next', slow+'.counts');
}
slowCounts();
const suspended = new Set();
const recovered = new Set();
const hold = ready + '.hold';
function snapshot() {
  fs.writeFileSync(ready + '.pending', JSON.stringify([suspended.size, recovered.size]));
  fs.renameSync(ready + '.pending', ready + '.evidence');
}
snapshot();

function count(key) {totals[key] = (totals[key] || 0) + 1;}
let lastSummary = '';
function report() {
  const summary = JSON.stringify({distinct: distinct.size,...totals});
  if (summary !== lastSummary) {
    console.log("LIBRARY Image requests (" + Math.round((Date.now() - started)/1000) + "s) " + summary);
    lastSummary = summary;
  }
}
setInterval(report,3000);
process.on('SIGTERM',()=>{report();process.exit(0);});
const server = http.createServer((req,res)=>{
  const path = req.url;
  const thumbnail = /^\/api\/assets\/[\da-f-]+\/thumbnail/i.test(path);
  const viewer = thumbnail && /[?&]size=preview(?:&|$)/i.test(path);
  const target = viewer ? path.split('?')[0] : '';
  if (viewer && fs.existsSync(hold)) {
    suspended.add(target);
    snapshot();
    const started = Date.now();
    const timer = setInterval(()=>{
      if (!fs.existsSync(hold) || Date.now()-started > 16000) {
        clearInterval(timer);
        res.destroy();
      }
    },70);
    req.on('error',()=>res.destroy());
    res.once('close',()=>clearInterval(timer));
    req.resume();
    return;
  }
  const isSmall = thumbnail && !viewer;
  const dropKey = thumbnail ? path.split('?')[0] : '';
  if (viewer && armed && !previouslyDelivered.has(target)) {
    unseenPreview.add(target);
    slowCounts();
  }
  function forward(){
  if (res.destroyed) return;
  const remote = http.request({host,port,path,method:req.method,headers:req.headers}, r => {
    if (viewer && unseenPreview.has(target) && r.statusCode === 200) {
      res.once('finish',()=>{ viewed.add(target);slowCounts(); });
    }
    if (viewer && suspended.has(target) && r.statusCode === 200) {
      res.once('finish',()=>{
        recovered.add(target);
        snapshot();
      });
    }
    res.writeHead(r.statusCode,r.headers);
    if (thumbnail) {
      count('thumb' + r.statusCode);
      if (r.statusCode===200 || r.statusCode===304) distinct.add(path.split('?')[0]);
    } else if (r.statusCode>=400) count('other' + r.statusCode);
    r.on('error', ()=>res.destroy());
    r.pipe(res);
  });
  res.on('close',()=>{if(!res.writableFinished){if(thumbnail) count('cancel');remote.destroy();}});
  req.on('error',()=>remote.destroy());
  remote.on('error',()=>{if(thumbnail) count('err');res.destroy();});
  req.pipe(remote);
  }
  if (isSmall && distinct.size >= 148 && !distinct.has(dropKey) && fs.existsSync(slow)){
    if (!armed) {
      for (const id of distinct) previouslyDelivered.add(id);
      armed = true;
    }
    blocked.add(dropKey);
    slowCounts();
    const since=Date.now();
    const timer=setInterval(()=>{
      if (!fs.existsSync(slow) || Date.now()-since > 45000) {
        clearInterval(timer);
        forward();
      }
    },45);
    req.once('error',()=>{clearInterval(timer);res.destroy()});
    res.once('close',()=>clearInterval(timer));
    return;
  }
  forward();
});
server.on('upgrade',(req,socket,head)=>{
  const backend = net.connect({host,port},()=>{
    backend.write(req.method+" "+req.url+" HTTP/1.1\r\n");
    for(let i=0;i<req.rawHeaders.length;i+=2) backend.write(req.rawHeaders[i]+": "+req.rawHeaders[i+1]+"\r\n");
    backend.write("\r\n");
    backend.write(head);
    socket.pipe(backend).pipe(socket);
  });
  socket.on('error',()=>backend.destroy());
  backend.on('error',()=>socket.destroy());
});
server.listen(0,host,()=>fs.writeFileSync(ready,String(server.address().port)));
