"""works.txt 와 people.txt 의 문서를 위키백과에서 받아 cache 폴더에 둔다.

    python -X utf8 fetch.py          문서 이름, 위키데이터 번호, 연도
    python -X utf8 fetch.py text     본문까지

서버에 부담을 주지 않게 한 번에 하나씩, 간격을 두고 요청한다. 받은 것은 다시 받지 않는다.
"""
import json, pathlib, sys, time, urllib.error, urllib.parse, urllib.request

here = pathlib.Path(__file__).parent
cache = here / 'cache'
cache.mkdir(exist_ok=True)

# 위키백과의 언어 연결이 넘겨주기 문서를 가리키는 것
MOVED = {'왕위자': '유자 왕'}

# 이름으로 찾아지지 않아 직접 찾아 둔 문서. 영어판의 다른 이름이거나, 넓은 문서의 한 대목이거나, 다른 언어판이다.
FOUND = {'String Quartets, Op. 77 (Haydn)': ('fr', 'Quatuors à cordes op. 77 de Joseph Haydn'), 'Piano Trio (Smetana)': ('en', 'Piano Trio in G minor (Smetana)'),
         'Czech Dances': ('en', 'Bedřich Smetana'), 'Félix Ayo': ('en', 'Felix Ayo')}

# 한국어 문서가 한두 줄뿐이라 영어 문서를 번역해 쓰는 것
SHORT = ['Aroldo', 'The Planets', 'Songs Without Words', 'Die Walküre', 'Götterdämmerung', 'Piano Concerto No. 21 (Mozart)', 'Serenade for Strings (Tchaikovsky)', 'Humoresques (Dvořák)', 'Piano Sonata No. 3 (Chopin)', 'Six moments musicaux (Rachmaninoff)',
         'Piano Sonata No. 6 (Prokofiev)', 'Piano Sonata No. 7 (Prokofiev)', 'Piano Sonata No. 8 (Prokofiev)', 'Violin Concerto (Brahms)', 'Bomsori Kim', 'Rafał Blechacz', 'Murray Perahia', 'Cecilia Bartoli']


def lines(name):
    return [[p.strip() for p in l.split('|')] for l in (here / name).read_text('utf8').splitlines() if l.strip() and not l.startswith('#')]


def load():
    composers, works = [], []
    for p in lines('works.txt'):
        if p[0].startswith('@'):
            composers.append(dict(key=p[0][1:], era=p[1], name=p[2], en=p[3], life=p[4], words=p[5], not_=p[6] if len(p) > 6 else ''))
        else:
            assert len(p) == 4, p
            works.append(dict(composer=composers[-1]['key'], year=int(p[0]), title=p[1], en=p[2], words=p[3]))
    people = [dict(name=p[0], en=p[1], words=p[2]) for p in lines('people.txt')]
    return composers, works, people


def api(site, **p):
    p.update(format='json', formatversion=2)
    for wait in (5, 20, 60, 120):
        time.sleep(0.6)
        try:
            r = json.loads(urllib.request.urlopen(urllib.request.Request(f'https://{site}/w/api.php', data=urllib.parse.urlencode(p).encode(), headers={'User-Agent': 'SoriSeojaeClassicalData/1.0'}), timeout=40).read())
            if 'error' not in r:
                return r
            print(r['error'].get('code'), flush=True)
        except urllib.error.HTTPError as e:
            wait = max(wait, int(e.headers.get('Retry-After') or 0))
            print('HTTP', e.code, '→', wait, '초 쉼', flush=True)
        time.sleep(wait)
    raise SystemExit('서버가 받지 않습니다. 나중에 다시 하세요.')


def pages(titles):
    """영어 문서 이름 → 실제 이름, 한국어 문서, 위키데이터 번호"""
    f = cache / 'pages.json'
    have = json.loads(f.read_text('utf8')) if f.exists() else {}
    todo = [t for t in dict.fromkeys(titles) if t not in have]
    for i in range(0, len(todo), 50):
        q = api('en.wikipedia.org', action='query', titles='|'.join(todo[i:i + 50]), prop='langlinks|pageprops', lllang='ko', lllimit=500, redirects=1)['query']
        to = {x['from']: (x['to'], x.get('tofragment')) for x in q.get('normalized', []) + q.get('redirects', [])}
        by = {p['title']: p for p in q['pages']}
        for t in todo[i:i + 50]:
            n, frag = t, None
            while n in to:
                n, frag = to[n][0], to[n][1] or frag
            p = by.get(n, {})
            have[t] = None if p.get('missing') or not p else dict(en=n, section=frag, ko=MOVED.get(k := (p.get('langlinks') or [{}])[0].get('title'), k), item=p.get('pageprops', {}).get('wikibase_item'), dis='disambiguation' in p.get('pageprops', {}))
        f.write_text(json.dumps(have, ensure_ascii=False, indent=0), 'utf8')
    return have


def years(items):
    f = cache / 'years.json'
    have = json.loads(f.read_text('utf8')) if f.exists() else {}
    todo = [t for t in dict.fromkeys(items) if t and t not in have]
    for i in range(0, len(todo), 50):
        for k, e in api('www.wikidata.org', action='wbgetentities', ids='|'.join(todo[i:i + 50]), props='claims')['entities'].items():
            have[k] = [int(c['mainsnak']['datavalue']['value']['time'][1:5]) for p in ('P571', 'P1191', 'P577', 'P580', 'P582') for c in e.get('claims', {}).get(p, []) if 'datavalue' in c['mainsnak']]
        f.write_text(json.dumps(have, indent=0), 'utf8')
    return have


def texts(lang, titles):
    """문서의 원문. 50개씩 받는다."""
    f = cache / f'text_{lang}.json'
    have = json.loads(f.read_text('utf8')) if f.exists() else {}
    todo = [t for t in dict.fromkeys(titles) if t not in have]
    for i in range(0, len(todo), 50):
        more = {}
        while True:
            r = api(f'{lang}.wikipedia.org', action='query', titles='|'.join(todo[i:i + 50]), prop='revisions', rvprop='ids|timestamp|content', rvslots='main', **more)
            for p in r['query']['pages']:
                if p.get('revisions'):
                    v = p['revisions'][0]
                    have[p['title']] = dict(rev=v['revid'], time=v['timestamp'], text=v['slots']['main']['content'])
            if 'continue' not in r:
                break
            more = r['continue']
        f.write_text(json.dumps(have, ensure_ascii=False), 'utf8')
        print(lang, min(i + 50, len(todo)), '/', len(todo), flush=True)
    return have


if __name__ == '__main__':
    composers, works, people = load()
    all_ = composers + works + people
    pg = pages([x['en'] for x in all_])
    yr = years([pg[w['en']]['item'] for w in works if pg[w['en']]])
    if 'text' not in sys.argv:
        for x in all_:
            p = pg[x['en']]
            if not p or p['dis'] or p['section']:
                print('문서 확인', x['en'], '→', p and (p['en'], p['section'], '동음이의' if p['dis'] else ''))
        seen = {}
        for w in works:
            p = pg[w['en']]
            if p and p['en'] in seen: print('같은 문서', w['title'], '=', seen[p['en']], '→', p['en'])
            if p: seen[p['en']] = w['title']
        for w in works:
            p = pg[w['en']]; y = yr.get(p['item']) if p else None
            if y and not min(y) - 1 <= w['year'] <= max(y) + 1: print('연도', w['composer'], w['title'], w['year'], '위키데이터', y)
        for n, l in (('작곡가', composers), ('작품', works), ('연주자', people)):
            print(n, len(l), '한국어', sum(bool(pg[x['en']] and pg[x['en']]['ko']) for x in l), '연도', sum(bool(pg[x['en']] and yr.get(pg[x['en']]['item'])) for x in l))
    else:
        good = [pg[x['en']] for x in all_ if pg[x['en']] and not pg[x['en']]['dis']]
        texts('ko', [p['ko'] for p in good if p['ko']])
        texts('en', [p['en'] for p in good if not p['ko']] + SHORT)
        for lang, title in FOUND.values(): texts(lang, [title])
        print('끝')
