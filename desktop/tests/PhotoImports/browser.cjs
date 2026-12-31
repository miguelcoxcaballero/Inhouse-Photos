// Run the actual browser adapter and canonical OAuth code, supplying synthetic
// provider responses at the navigation boundary. No live Google account or key.
'use strict';
const assert = require('node:assert/strict');
const vm = require('node:vm');
const { webcrypto, createHash } = require('node:crypto');
const start = new URL(process.argv[2]);
const mode = process.argv[3];
const { origin } = start;
const state = new Map();
const storage = {
  getItem: key => state.get(key) ?? null,
  setItem: (key,value) => state.set(key,value),
  removeItem: key => state.delete(key),
};
async function page(url) {
  const response = await fetch(url);
  assert.equal(response.status, 200);
  assert.equal(response.headers.get('cache-control'), 'no-store');
  assert.match(response.headers.get('content-security-policy'), /frame-ancestors 'none'/);
  const html = await response.text();
  assert(!html.includes('synthetic-private-value'));
  assert(!html.includes('synthetic-real-access'));
  assert(!html.includes('synthetic-refresh'));
  const script = html.match(/<script nonce='[0-9a-f]+'>([\s\S]+)<\/script>/)[1];
  return new Promise((resolve,reject)=>{
    const context = {
      URL, URLSearchParams, TextEncoder, crypto:webcrypto, btoa, AbortController,
      setTimeout:(...args) => setTimeout(...args).unref(), clearTimeout,
      document:{getElementById:()=>({set textContent(value){ if(value.startsWith('Ya puedes volver'))resolve('drive'); }})}, window:{sessionStorage:storage},
      location:{origin,search:new URL(url).search,replace:resolve}, history:{replaceState(){}},
      fetch:async (path,options) => {
        assert(['\/exchange','\/cancel'].includes(path));
        const reply=await fetch(new URL(path,origin),{...options, headers:{...options.headers,Origin:origin}});
        assert.equal(reply.status,200);
        const text=await reply.clone().text();
        assert(!text.includes('synthetic-real-access')&&!text.includes('synthetic-refresh'));
        if (path==='/cancel') resolve('cancelled');
        return reply;
      },
    };
    Promise.resolve(vm.runInNewContext(script,context)).catch(reject);
  });
}
(async()=>{
  const notAllowed=await fetch(origin+'/exchange',{method:'POST',body:'',headers:{Origin:origin}});
  assert.equal(notAllowed.status,404);
  const sent=new URL(await page(start));
  assert.equal(sent.origin,'https://accounts.google.com');
  const q=sent.searchParams;
  assert.equal(q.get('scope'),mode==='drive'?'https://www.googleapis.com/auth/drive.readonly':'https://www.googleapis.com/auth/photospicker.mediaitems.readonly');
  assert.equal(q.get('include_granted_scopes'),'false');
  assert.equal(q.get('redirect_uri'),origin+'/');
  assert.equal(q.get('code_challenge_method'),'S256');
  assert.equal(q.get('response_type'),'code');
  const pending=JSON.parse(state.get('inhouse-photos-transaction'));
  assert.equal(createHash('sha256').update(pending.verifier).digest('base64url'),q.get('code_challenge'));
  const next=await page(origin+'/?code=demo&state='+(mode==='cancel'?'mismatch':q.get('state')));
  assert.equal(next,mode==='drive'?'drive':mode==='cancel'?'cancelled':'https://photos.google.com/picker/demo');
  assert.equal(storage.getItem('inhouse-photos-proof'),null);
  assert.equal(storage.getItem('inhouse-photos-transaction'),null);
  assert.equal(storage.getItem('inhouse-photos-picker'),null);
})().catch(error=>{ console.error(error); process.exitCode=1; });
