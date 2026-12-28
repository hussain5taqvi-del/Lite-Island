using System.Net;

namespace LiteIsland;

/// <summary>The page that opens on the phone after the QR code is scanned (works on iPhone and Android, no app).</summary>
internal static class PhoneLinkPage
{
    public static string Html(string host) => Page.Replace("@@HOST@@", WebUtility.HtmlEncode(host));

    private const string Page = """
<!doctype html><html lang="en"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<meta name="color-scheme" content="dark light"><title>LiteIsland</title>
<style>
:root{--bg:#050507;--card:#141418;--line:#25252b;--text:#f5f5f7;--dim:#9a9aa6;--acc:#38bdf8;--on:#04121c;--fill:#1d1d23}
@media(prefers-color-scheme:light){:root{--bg:#f2f2f6;--card:#fff;--line:#e2e2e8;--text:#17171b;--dim:#6b6b75;--on:#fff;--acc:#0a84ff;--fill:#eeeef3}}
*{box-sizing:border-box;-webkit-tap-highlight-color:transparent}
body{margin:0;background:var(--bg);color:var(--text);font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,sans-serif;-webkit-font-smoothing:antialiased;padding:max(18px,env(safe-area-inset-top)) 16px 48px}
.w{max-width:520px;margin:0 auto}
.top{display:flex;align-items:center;gap:10px;margin:6px 2px 18px}
.logo{width:34px;height:34px;border-radius:10px;background:#000;display:grid;place-items:center;border:1px solid var(--line)}
.logo i{display:block;width:16px;height:9px;border-radius:5px;background:#fff}
.top b{font-size:17px;letter-spacing:-.02em}.top span{display:block;color:var(--dim);font-size:12.5px}
.dot{margin-left:auto;font-size:12.5px;color:var(--dim);display:flex;align-items:center;gap:6px}
.dot i{width:8px;height:8px;border-radius:50%;background:#30d158;display:block}.dot.off i{background:#ff453a}
.card{background:var(--card);border:1px solid var(--line);border-radius:22px;padding:16px;margin-bottom:14px}
h2{font-size:13px;text-transform:uppercase;letter-spacing:.06em;color:var(--dim);margin:0 0 12px;font-weight:600}
.btn{display:flex;align-items:center;justify-content:center;gap:8px;background:var(--acc);color:var(--on);font-weight:700;font-size:16px;border-radius:15px;padding:15px;border:0;width:100%;font-family:inherit}
.btn.alt{background:var(--fill);color:var(--text)}
.btn:active,.k:active,.mini:active{transform:scale(.97)}
.two{display:grid;grid-template-columns:1fr 1fr;gap:10px}
.grid{display:grid;grid-template-columns:repeat(3,1fr);gap:10px}
.k{background:var(--fill);color:var(--text);border:0;border-radius:14px;padding:15px 6px;font-size:14.5px;font-weight:600;font-family:inherit}
textarea{width:100%;min-height:84px;border-radius:14px;border:1px solid var(--line);background:var(--fill);color:var(--text);padding:12px;font:inherit;font-size:16px;resize:vertical;margin-bottom:10px}
input[type=file]{display:none}
.row{background:var(--fill);border-radius:15px;padding:12px 14px;margin-top:10px}
.nm{font-weight:600;font-size:15px;word-break:break-word}
.st{display:flex;justify-content:space-between;color:var(--dim);font-size:13px;margin-top:4px}
.bar{height:4px;border-radius:2px;background:var(--line);margin-top:9px;overflow:hidden}
.bar i{display:block;height:100%;width:0;background:var(--acc);border-radius:2px;transition:width .15s}
.acts{display:flex;gap:8px;margin-top:10px;flex-wrap:wrap}
.mini{display:inline-block;background:var(--acc);color:var(--on);font-weight:700;font-size:13.5px;border-radius:11px;padding:9px 14px;text-decoration:none;border:0;font-family:inherit}
.mini.alt{background:var(--card);color:var(--text);border:1px solid var(--line)}
.txt{white-space:pre-wrap;word-break:break-word;font-size:15px;user-select:text;-webkit-user-select:text}
.ok{color:#30d158}.bad{color:#ff453a}
.hint{color:var(--dim);font-size:12.5px;line-height:1.5;margin:10px 2px 0}
.empty{color:var(--dim);font-size:14px;text-align:center;padding:8px 0}
</style></head><body><div class="w">
<div class="top"><div class="logo"><i></i></div><div><b>LiteIsland</b><span>Connected to @@HOST@@</span></div><div class="dot" id="dot"><i></i><span id="dt">Connected</span></div></div>

<div class="card"><h2>Send to PC</h2>
<div class="two">
<label class="btn" for="f1">Photos &amp; files</label>
<label class="btn alt" for="f2">Take photo</label>
</div>
<input id="f1" type="file" multiple><input id="f2" type="file" accept="image/*" capture="environment">
<div id="ups"></div>
<p class="hint">Files go straight to your PC over Wi-Fi, into Downloads &rsaquo; LiteIsland Phone.</p></div>

<div class="card"><h2>Text &amp; links to PC</h2>
<textarea id="tx" placeholder="Type or paste text or a link"></textarea>
<button class="btn" id="sendtx">Send to PC clipboard</button>
<div id="txs" class="hint"></div></div>

<div class="card"><h2>From your PC</h2>
<div id="items"><div class="empty">Nothing yet. Drop files or text in the LiteIsland window on your PC.</div></div>
<p class="hint">iPhone: tap View, then press and hold the photo or video and choose Save to Photos. Other files go to the Files app. Android: tap Download.</p></div>

<div class="card"><h2>PC clipboard</h2>
<button class="btn alt" id="getclip">Get PC clipboard</button>
<div id="clip"></div></div>

<div class="card"><h2>Remote</h2>
<div class="grid">
<button class="k" data-c="prev">Previous</button><button class="k" data-c="playpause">Play / Pause</button><button class="k" data-c="next">Next</button>
<button class="k" data-c="voldown">Volume &minus;</button><button class="k" data-c="mute">Mute</button><button class="k" data-c="volup">Volume +</button>
<button class="k" data-c="left">Slide back</button><span></span><button class="k" data-c="right">Slide next</button>
</div></div>
</div>
<script>
var B=location.pathname.replace(/\/?$/,'/');
function $(i){return document.getElementById(i)}
function esc(s){return String(s).replace(/[&<>"']/g,function(c){return {'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]})}
function sz(n){if(n<1024)return n+' B';if(n<1048576)return (n/1024).toFixed(0)+' KB';if(n<1073741824)return (n/1048576).toFixed(1)+' MB';return (n/1073741824).toFixed(2)+' GB'}
function copy(t,b){var a=document.createElement('textarea');a.value=t;a.style.cssText='position:fixed;opacity:0;top:0';document.body.appendChild(a);a.focus();a.select();try{a.setSelectionRange(0,a.value.length)}catch(e){}var ok=false;try{ok=document.execCommand('copy')}catch(e){}document.body.removeChild(a);b.textContent=ok?'Copied':'Press and hold the text to copy'}
function isUrl(t){return /^https?:\/\/\S+$/i.test(t.trim())}

/* ---- upload ---- */
var queue=[],busy=false;
function addFiles(list){for(var i=0;i<list.length;i++){queue.push(list[i])}if(!busy)next()}
function next(){
  var f=queue.shift();if(!f){busy=false;return}busy=true;
  var d=document.createElement('div');d.className='row';
  d.innerHTML='<div class="nm"></div><div class="st"><span class="s1">Sending...</span><span>'+sz(f.size)+'</span></div><div class="bar"><i></i></div>';
  d.firstChild.textContent=f.name||'file';$('ups').insertBefore(d,$('ups').firstChild);
  var s1=d.querySelector('.s1'),bar=d.querySelector('.bar i');
  var x=new XMLHttpRequest();x.open('POST',B+'up');x.setRequestHeader('X-Name',encodeURIComponent(f.name||'file'));
  x.upload.onprogress=function(e){if(e.lengthComputable)bar.style.width=(e.loaded*100/e.total)+'%'};
  x.onload=function(){if(x.status==200){bar.style.width='100%';s1.textContent='Sent to PC';s1.className='s1 ok'}else{s1.textContent='Failed';s1.className='s1 bad'}next()};
  x.onerror=function(){s1.textContent='Failed';s1.className='s1 bad';next()};
  x.send(f);
}
$('f1').onchange=function(){addFiles(this.files);this.value=''};
$('f2').onchange=function(){addFiles(this.files);this.value=''};

/* ---- text to PC ---- */
$('sendtx').onclick=function(){
  var t=$('tx').value;if(!t.trim()){$('txs').textContent='Type something first';return}
  fetch(B+'text',{method:'POST',body:t}).then(function(r){return r.json()}).then(function(j){
    if(j.ok){$('txs').textContent='Copied to your PC clipboard';$('tx').value=''}else{$('txs').textContent='Could not send'}
  }).catch(function(){$('txs').textContent='Could not send'});
};

/* ---- PC clipboard ---- */
$('getclip').onclick=function(){
  fetch(B+'clip').then(function(r){return r.json()}).then(function(j){
    var c=$('clip');
    if(!j.ok){c.innerHTML='<p class="hint">Turned off. On your PC, open LiteIsland &rsaquo; Phone and switch on clipboard access.</p>';return}
    if(!j.text){c.innerHTML='<p class="hint">The PC clipboard has no text.</p>';return}
    c.innerHTML='<div class="row"><div class="txt"></div><div class="acts"><button class="mini">Copy</button></div></div>';
    c.querySelector('.txt').textContent=j.text;
    var b=c.querySelector('button');b.onclick=function(){copy(j.text,b)};
  }).catch(function(){$('clip').innerHTML='<p class="hint">Could not reach the PC.</p>'});
};

/* ---- remote ---- */
var ks=document.querySelectorAll('.k');
for(var i=0;i<ks.length;i++){ks[i].onclick=function(){fetch(B+'cmd',{method:'POST',body:this.getAttribute('data-c')}).catch(function(){})}}

/* ---- list from PC ---- */
var last='';
function viewable(n){return /\.(jpe?g|png|gif|webp|heic|mp4|m4v|mov|webm|mp3|m4a|wav|pdf)$/i.test(n)}
function render(items){
  var h='';
  if(!items.length){$('items').innerHTML='<div class="empty">Nothing yet. Drop files or text in the LiteIsland window on your PC.</div>';return}
  var box=$('items');box.innerHTML='';
  items.slice().reverse().forEach(function(it){
    var d=document.createElement('div');d.className='row';
    if(it.kind==='text'){
      d.innerHTML='<div class="txt"></div><div class="acts"><button class="mini">Copy</button></div>';
      d.querySelector('.txt').textContent=it.text;
      var b=d.querySelector('button');b.onclick=function(){copy(it.text,b)};
      if(isUrl(it.text)){var a=document.createElement('a');a.className='mini alt';a.textContent='Open';a.href=it.text.trim();a.target='_blank';d.querySelector('.acts').appendChild(a)}
    }else{
      d.innerHTML='<div class="nm"></div><div class="st"><span></span><span>'+sz(it.size)+'</span></div><div class="acts"></div>';
      d.querySelector('.nm').textContent=it.name;
      var acts=d.querySelector('.acts');
      if(viewable(it.name)){var v=document.createElement('a');v.className='mini alt';v.textContent='View';v.href=B+'f/'+it.id;v.target='_blank';acts.appendChild(v)}
      var dl=document.createElement('a');dl.className='mini';dl.textContent='Download';dl.href=B+'f/'+it.id+'?dl=1';dl.setAttribute('download',it.name);acts.appendChild(dl);
    }
    box.appendChild(d);
  });
}
function setDot(ok){$('dot').className='dot'+(ok?'':' off');$('dt').textContent=ok?'Connected':'Reconnecting'}
function poll(){
  fetch(B+'state',{cache:'no-store'}).then(function(r){return r.json()}).then(function(j){
    setDot(true);var s=JSON.stringify(j.items);if(s!==last){last=s;render(j.items)}
  }).catch(function(){setDot(false)});
}
poll();setInterval(poll,2000);
</script></body></html>
""";
}
