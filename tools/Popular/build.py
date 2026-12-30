"""genres.txt 와 위키백과의 글로 src/Music.Core/Popular/popular.json 을 만든다.

    python -X utf8 build.py          만들기
    python -X utf8 build.py todo     번역이 필요한 갈래의 영어 도입부 보기

갈래의 글만 프로그램에 담는다. 한국어 문서가 없거나 한두 줄뿐이면 translations.txt 의 번역을 쓴다. 가수의 글은
프로그램이 화면을 열 때 받으므로 여기서는 문서 이름만 확인해 적는다. 받기와 다듬기는 tools/Classical 의 것을 함께 쓴다.
글은 위키백과에서 왔으므로 CC BY-SA 4.0 을 따른다.
"""
import json, pathlib, sys
sys.path.insert(0, str(pathlib.Path(__file__).parent.parent / 'Classical'))
import build as classical, fetch

here = pathlib.Path(__file__).parent
fetch.here, fetch.cache = here, here / 'cache'
fetch.cache.mkdir(exist_ok=True)


def load():
    genres = []
    for p in fetch.lines('genres.txt'):
        if p[0].startswith('@'): genres.append(dict(key=p[0][1:], group=p[1], name=p[2], years=p[3], doc=p[4], artists=[]))
        else: genres[-1]['artists'].append(dict(name=p[0], doc=p[1], words=[w.strip() for w in p[2].split(';') if w.strip()] if len(p) > 2 else []))
    return genres


def korean(titles):
    """한국어 문서 이름 → 실제 이름, 영어 문서"""
    f = fetch.cache / 'pages_ko.json'
    have = json.loads(f.read_text('utf8')) if f.exists() else {}
    todo = [t for t in dict.fromkeys(titles) if t not in have]
    for i in range(0, len(todo), 50):
        q = fetch.api('ko.wikipedia.org', action='query', titles='|'.join(todo[i:i + 50]), prop='langlinks|pageprops', lllang='en', lllimit=500, redirects=1)['query']
        to = {x['from']: x['to'] for x in q.get('normalized', []) + q.get('redirects', [])}
        by = {p['title']: p for p in q['pages']}
        for t in todo[i:i + 50]:
            n = t
            while n in to: n = to[n]
            p = by.get(n, {})
            have[t] = None if not p or p.get('missing') else dict(ko=n, en=(p.get('langlinks') or [{}])[0].get('title'), dis='disambiguation' in p.get('pageprops', {}))
    f.write_text(json.dumps(have, ensure_ascii=False, indent=0), 'utf8')
    return have


def main():
    genres = load()
    docs = [g['doc'] for g in genres] + [a['doc'] for g in genres for a in g['artists']]
    en, ko = fetch.pages([d for d in docs if not d.startswith('ko:')]), korean([d[3:] for d in docs if d.startswith('ko:')])
    page = lambda d: ko[d[3:]] if d.startswith('ko:') else en[d]
    for d in dict.fromkeys(docs):
        if not page(d) or page(d)['dis']: print('문서 확인', d, page(d))
    tr = classical.translations()
    text = fetch.texts('ko', [page(g['doc'])['ko'] for g in genres if page(g['doc']) and page(g['doc'])['ko']])
    source = fetch.texts('en', [page(g['doc'])['en'] for g in genres if page(g['doc']) and page(g['doc'])['en']])
    todo, used = [], set()

    def article(g):
        p = page(g['doc'])
        if g['key'] in tr:
            used.add(g['key'])
            return dict(lang='en', title=p['en'], revision=source[p['en']]['rev'], text=tr[g['key']])
        t = classical.excerpt(text[p['ko']]['text']) if p and p['ko'] else ''
        if len(t) < 300: todo.append((g, t))
        return dict(lang='ko', title=p['ko'], revision=text[p['ko']]['rev'], text=t) if t else None

    data = dict(genres=[dict(key=g['key'], group=g['group'], name=g['name'], years=g['years'], article=article(g),
                             artists=[dict(name=a['name'], ko=page(a['doc'])['ko'], en=page(a['doc'])['en'], words=a['words']) for a in g['artists'] if page(a['doc'])]) for g in genres])
    if 'todo' in sys.argv:
        for g, t in todo: print('@@', g['key'], '|', t); print(' '.join(x for l in classical.plain(source[page(g['doc'])['en']]['text'])[:1] for x in l[1])[:1800], '\n')
        return
    out = here.parent.parent / 'src' / 'Music.Core' / 'Popular' / 'popular.json'
    out.parent.mkdir(exist_ok=True)
    out.write_text(json.dumps(data, ensure_ascii=False, indent=1) + '\n', 'utf8', newline='\n')
    print(f"{out.stat().st_size/1000:.0f}KB  갈래 {len(genres)}  가수 {len({a['doc'] for g in genres for a in g['artists']})}  번역 필요 {[g['key'] for g, _ in todo]}")
    if set(tr) - used: print('쓰이지 않은 번역', set(tr) - used)


if __name__ == '__main__':
    main()
