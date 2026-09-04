import json, urllib.request, urllib.parse

UA = {'User-Agent': 'GalenQ/0.9 research'}
def get(url, timeout=40):
    req = urllib.request.Request(url, headers=UA)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r:
            return r.status, r.read()
    except Exception as e:
        return type(e).__name__, str(e)[:80].encode()

# ---- 1. 全文搜索 API 的响应结构（关键：hits 里每条有哪些字段）----
s, body = get('https://openlibrary.org/search/inside.json?q=morphogenesis')
d = json.loads(body)
print('[1] top-level keys:', list(d.keys()))
hits = d.get('hits', {})
print('    hits keys:', list(hits.keys()))
print('    total:', hits.get('total'))
docs = hits.get('hits', [])
print('    returned:', len(docs))
if docs:
    print('    first doc keys:', list(docs[0].keys()))
    import json as j
    print('    first doc sample:', j.dumps(docs[0], ensure_ascii=False)[:600])

# ---- 2. 分页与过滤参数探测 ----
for extra in ['&page=2', '&page=2&hits_per_page=5', '&fields=identifier,title']:
    s, body = get('https://openlibrary.org/search/inside.json?q=morphogenesis&' + extra)
    ok = 'application/json' in str(s)
    try:
        dd = json.loads(body); n = len(dd.get('hits', {}).get('hits', []))
        first = dd.get('hits', {}).get('hits', [{}])[0]
        ident = None
        if isinstance(first, dict):
            f = first.get('_source', first)
            ident = f.get('identifier') or f.get('edition_key') or f.get('ia')
        print(f'[2] {extra!r}: status={s} docs={n} first_id={ident}')
    except Exception as e:
        print(f'[2] {extra!r}: status={s} parse-fail {str(e)[:60]}')

# ---- 3. metadata API 用真实 identifier（从上次结果取）----
iid = 'pubmed-PMC4071413'
s, body = get(f'https://archive.org/metadata/{iid}')
print('[3] metadata', iid, ':', s)
try:
    d = json.loads(body)
    m = d.get('metadata', {})
    print('    title:', str(m.get('title'))[:60])
    print('    server:', d.get('server'), '| dir:', str(d.get('dir'))[:50])
    print('    files:', len(d.get('files', [])), 'formats:', list({f.get('format') for f in d.get('files', [])})[:6])
    # ---- 4. 单 item 全文搜索 inside.php（用真实 server/dir）----
    if d.get('server') and d.get('dir'):
        u = (f"https://{d['server']}/fulltext/inside.php?item_id={iid}&doc={iid}"
             f"&path={urllib.parse.quote(d['dir'])}&q=morphogenesis")
        s, body = get(u)
        print('[4] inside.php:', s, '| head:', body[:250])
    else:
        print('[4] inside.php skipped (no server/dir in metadata)')
except Exception as e:
    print('    parse fail:', str(e)[:120])

# ---- 5. 限流探测：连续 8 次快速请求 ----
codes = []
for i in range(8):
    s, _ = get('https://openlibrary.org/search/inside.json?q=biology&page=1')
    codes.append(str(s))
print('[5] rate-limit probe (8 rapid):', ' '.join(codes))