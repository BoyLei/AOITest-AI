"""Opt-in: fetch comparison sources only. Does not execute downloaded content."""
import hashlib,json,urllib.request,pathlib
here=pathlib.Path(__file__).resolve().parent
for target,item in json.loads((here/'upstream.lock.json').read_text()).items():
 p=here.parent/target;url=item['url']
 if not url.startswith('https://raw.githubusercontent.com/'):raise ValueError(url)
 data=p.read_bytes() if p.exists() else urllib.request.urlopen(url,timeout=30).read()
 digest=hashlib.sha1(b'blob '+str(len(data)).encode()+b'\0'+data).hexdigest()
 if digest!=item['blob']:raise ValueError('unexpected Git blob: '+target)
 if not p.exists():p.parent.mkdir(parents=True,exist_ok=True);p.write_bytes(data)
 print(target,digest)
