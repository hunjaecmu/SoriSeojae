"""모은 자료로 src/Music.Core/Classical/classical.json 을 만든다.

    python -X utf8 build.py          만들기
    python -X utf8 build.py todo     번역이 필요한 영어 문서 보기

한국어 문서는 도입부와 배경 문단을 발췌한다. 한국어 문서가 없으면 translations.txt 에 적은 번역을 쓴다. 다른 이름이나 다른 언어판의 문서는 fetch.py 의 FOUND 에 적는다.
글은 위키백과에서 왔으므로 CC BY-SA 4.0 을 따른다.
"""
import html, json, re, sys
import fetch

LIMIT = 1300
WANTED = re.compile(r'배경|경위|역사|개요|개설|작곡|초연|성립|유래|생애|약력|경력|소개|탄생|창작|설명|해설|배경과|Background|History|Composition|Biography|Life')


def plain(w):
    """위키 원문 → (제목, 문단들) 목록"""
    w = re.sub(r'<!--.*?-->', '', w, flags=re.S)
    w = re.sub(r'<ref[^>/]*/>|<ref.*?</ref>', '', w, flags=re.S | re.I)
    w = re.sub(r'<(score|gallery|math|table|timeline|syntaxhighlight|div)\b.*?</\1>', '', w, flags=re.S | re.I)

    def template(m):
        p = [x.strip() for x in m[1].split('|')]
        n = p[0].lower()
        if n in ('lang', '언어'): return p[2] if len(p) > 2 else ''
        if n in ('llang', 'ruby', '본문', '더 보기'): return p[1] if n == 'ruby' and len(p) > 1 else ''
        if n in ('nihongo', '일본어 표기', 'nobr', 'nowrap', 'nbsp', '작은따옴표', 'abbr', 'small', '작게'): return p[1] if len(p) > 1 else ' '
        if n == '음표' or n.startswith('music'): return {'flat': '♭', 'sharp': '♯', '플랫': '♭', '샤프': '♯'}.get(p[1].lower() if len(p) > 1 else '', '')
        return ''
    for _ in range(12):
        n = re.sub(r'\{\{((?:[^{}]|\{(?!\{)|\}(?!\}))*)\}\}', template, w)
        if n == w: break
        w = n
    for _ in range(4): w = re.sub(r'\{\|(?:(?!\{\|).)*?\|\}', '', w, flags=re.S)
    for _ in range(4): w = re.sub(r'\[\[(?:파일|그림|File|Image|분류|Category|file|image)\s*:(?:[^\[\]]|\[\[[^\[\]]*\]\]|\[[^\[\]]*\])*\]\]', '', w)
    w = re.sub(r'\[\[(?:[^\[\]|]*\|)?([^\[\]|]*)\]\]', r'\1', w)
    w = w.replace('[[', '').replace(']]', '')
    w = re.sub(r'\[https?://\S+\s*([^\]]*)\]', r'\1', w)
    w = re.sub(r"'{2,}", '', w)
    w = re.sub(r'<br\s*/?>', ' ', w, flags=re.I)
    w = html.unescape(html.unescape(re.sub(r'<[^>]+>', '', w))).replace('\xa0', ' ')
    w = re.split(r'다음은 [^\n]*서문을 번역한 것', w)[0]  # 출판사의 글을 옮겨 붙인 문서가 있다. 위키백과의 사용 조건이 미치지 않으므로 뺀다.
    out = [('', [])]
    for line in w.splitlines():
        h = re.match(r'^(={2,6})\s*(.*?)\s*\1\s*$', line)
        if h:
            out.append((h[2], []))
            continue
        line = line.strip()
        if not line or line[0] in '*#:;|!{}' or line.startswith('__'): continue
        line = re.sub(r'\(\s*[,;:、·\s]*\)', '', line)
        line = re.sub(r'\(\s*[,;:]\s*', '(', line)
        line = re.sub(r'[,;:]\s*\)', ')', line)
        line = re.sub(r'\s+([,.)])', r'\1', re.sub(r'[ \t]+', ' ', line)).strip()
        line = re.sub(r'\[([^\[\]]*)\]', r'\1', line)
        line = re.sub(r'([,;])(?:\s*[,;])+', r'\1', line)
        line = re.sub(r'\((?:\s*[,;:])*\s*', '(', line)
        line = re.sub(r'(?<=[가-힣]),(?=\d)', ', ', line)
        if len(line) > 12 and not line.endswith(':'): out[-1][1].append(line)
    return out


def excerpt(w):
    parts = plain(w)
    lines = list(parts[0][1])
    for title, body in parts[1:]:
        if WANTED.search(title): lines += body
    if sum(map(len, lines)) < 200:
        for title, body in parts[1:]:
            if not re.search(r'각주|참고|외부|같이|음반|References|External|See also', title) and body and body[0] not in lines: lines += body
    text, out = 0, []
    for l in lines:
        if text + len(l) > LIMIT:
            if text >= 500: break
            cut = max(l.rfind('다. ', 0, LIMIT - text), l.rfind('. ', 0, LIMIT - text))
            if cut < 60: break
            out.append(l[:cut + (3 if l[cut] == '다' else 1)].strip()); break
        out.append(l); text += len(l)
    return '\n'.join(out)


def slug(s):
    import unicodedata
    s = unicodedata.normalize('NFKD', s).encode('ascii', 'ignore').decode().lower()
    return re.sub(r'[^a-z0-9]+', '-', re.sub(r'\([^)]*\)', '', s)).strip('-')


def translations():
    f, out = fetch.here / 'translations.txt', {}
    if f.exists():
        for block in re.split(r'^@@ ', f.read_text('utf8'), flags=re.M)[1:]:
            name, body = block.split('\n', 1)
            out[name.strip()] = body.strip()
    return out


def main():
    composers, works, people = fetch.load()
    read = lambda n: json.loads((fetch.cache / n).read_text('utf8'))
    pages, ko, en, tr = read('pages.json'), read('text_ko.json'), read('text_en.json'), translations()
    todo, used = [], set()

    def article(x):
        if x['en'] in fetch.FOUND:
            lang, title = fetch.FOUND[x['en']]
            used.add(x['en'])
            return dict(lang=lang, title=title, revision=read(f'text_{lang}.json')[title]['rev'], text=tr[x['en']])
        p = pages.get(x['en'])
        if not p or p['dis']: return None
        if p['ko'] and p['ko'] in ko and p['en'] not in tr:
            t = excerpt(ko[p['ko']]['text'])
            if len(t) >= 40: return dict(lang='ko', title=p['ko'], revision=ko[p['ko']]['rev'], text=t)
        if p['en'] in tr:
            used.add(p['en'])
            return dict(lang='en', title=p['en'], revision=en[p['en']]['rev'], text=tr[p['en']])
        todo.append(p['en'])
        return None

    split = lambda s: [w.strip() for w in s.split(';') if w.strip()]
    data = dict(
        made=max(v['time'] for v in ko.values())[:10],
        composers=[dict(key=c['key'], era=c['era'], name=c['name'], life=c['life'], words=split(c['words']), **{'not': split(c['not_'])}, article=article(c)) for c in composers],
        works=[dict(id=w['composer'] + '/' + slug(w['en']), composer=w['composer'], year=w['year'], title=w['title'], words=split(w['words']), article=article(w)) for w in works],
        performers=[dict(name=p['name'], words=split(p['words']), article=article(p)) for p in people])
    ids = [w['id'] for w in data['works']]
    assert len(ids) == len(set(ids)), [i for i in ids if ids.count(i) > 1]
    if 'todo' in sys.argv:
        for t in dict.fromkeys(todo):
            lead = plain(en[t]['text'])[0][1] if t in en else ['(원문 없음)']
            print('@@', t); print(' '.join(lead)[:int(sys.argv[2]) if len(sys.argv) > 2 else 600]); print()
        return
    out = fetch.here.parent.parent / 'src' / 'Music.Core' / 'Classical' / 'classical.json'
    out.write_text(json.dumps(data, ensure_ascii=False, indent=1), 'utf8')
    everything = data['composers'] + data['works'] + data['performers']
    print(f"{out.stat().st_size/1e6:.1f}MB  설명 {sum(bool(x['article']) for x in everything)}/{len(everything)}  한국어 {sum(bool(x['article']) and x['article']['lang']=='ko' for x in everything)}  번역 필요 {len(set(todo))}")
    if set(tr) - used: print('쓰이지 않은 번역', set(tr) - used)


if __name__ == '__main__':
    main()
