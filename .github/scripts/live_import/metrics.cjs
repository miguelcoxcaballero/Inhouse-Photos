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
  const remote = http.request({host,port,path,method:req.method,headers:req.headers}, r => {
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
