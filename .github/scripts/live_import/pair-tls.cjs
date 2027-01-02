// An HTTPS endpoint for the emulator only. The runner binds the outside
// port to loopback. Do not retain paths, identifiers, headers or bodies.
const https=require('node:https'), http=require('node:http'), fs=require('node:fs'), net=require('node:net');
const server=https.createServer({
  key:fs.readFileSync('/run/qa/leaf.key'),
  cert:fs.readFileSync('/run/qa/leaf.crt')
},(req,res)=>{
  const upstream=http.request({
    hostname:'server', port:2283, path:req.url, method:req.method,
    headers:{...req.headers,'x-forwarded-proto':'https'}
  }, r=>{
    res.writeHead(r.statusCode,r.headers);
    r.on('error',()=>res.destroy());
    r.pipe(res);
  });
  res.on('close',()=>{ if(!res.writableFinished)upstream.destroy(); });
  req.on('error',()=>upstream.destroy());
  upstream.on('error',()=>res.destroy());
  req.pipe(upstream);
});
server.on('upgrade',(req,socket,head)=>{
  const upstream=net.connect({host:'server',port:2283},()=>{
    upstream.write(req.method+' '+req.url+' HTTP/1.1\r\n');
    for(let i=0;i<req.rawHeaders.length;i+=2)upstream.write(req.rawHeaders[i]+': '+req.rawHeaders[i+1]+'\r\n');
    upstream.write('X-Forwarded-Proto: https\r\n\r\n');
    if(head.length)upstream.write(head);
    socket.pipe(upstream).pipe(socket);
  });
  socket.on('error',()=>upstream.destroy());
  upstream.on('error',()=>socket.destroy());
});
server.listen(8443,'0.0.0.0');
