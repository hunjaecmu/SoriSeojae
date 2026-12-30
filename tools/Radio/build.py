"""라디오 방송 목록(stations.json)을 Radio Browser 에서 받아 만든다.

    python -X utf8 build.py

Radio Browser(https://www.radio-browser.info)는 사람들이 함께 모으는 방송 목록이고, 자료는 퍼블릭 도메인이다.
아래의 번호는 그 목록의 방송 번호(stationuuid)다. 방송국이 직접 내보내는 주소만 고르고, 다른 사람이 되돌려
내보내는 주소와 TV, 열어 보니 소리가 나지 않는 것은 넣지 않는다. 이름과 지역, 편성표는 여기서 정한다.
"""
import json, pathlib, urllib.parse, urllib.request

PICKED = [
    # 번호, 이름, 묶음, 지역, 편성표
    ('3058649c-068d-43e8-8c47-4a5a89dbdc4c', 'CBS 표준FM', 'CBS', '전국', 'cbs-fm'),
    ('9b8512b7-436d-4da8-8777-633ad9b6671f', 'CBS JOY4U', 'CBS', '전국', 'cbs-joy4u'),
    ('4540380c-8d7c-49da-b0dc-699c1fb30ebc', 'EBS FM', 'EBS', '전국', None),
    ('6ad5927a-7ef7-456c-ad54-059873ff9f28', 'TBS FM', 'TBS', '서울', 'tbs-fm'),
    ('cd7512bf-adfb-455a-b982-ce2cd55244bf', 'TBS eFM', 'TBS', '서울', 'tbs-efm'),
    ('f9ab75ae-a4ce-440a-8b29-1dab8ba76f5c', 'TBN 경인교통방송', '교통방송', '경기·인천', None),
    ('6240924d-bc3a-4cd6-8e09-399dbdeb0a36', 'TBN 울산교통방송', '교통방송', '울산', None),
    ('2f47d2d9-ac17-49cd-9e1c-b5b295800e37', '국악방송', '국악방송', '전국', None),
    ('a5e6a0b8-b68e-4931-80c6-1861299fad86', 'FEBC 서울극동방송', '극동방송', '서울', None),
    ('e9307192-2116-4d23-a2a2-93a0e662150a', 'FEBC 제주극동방송', '극동방송', '제주', None),
    ('d9db0a16-9100-4917-b5f5-bd48a42a1e70', '경인방송 iFM', '지역 방송', '경기·인천', 'ifm'),
    ('c60ab0ce-723c-43a9-85a4-ff544710f27f', 'OBS 라디오', '지역 방송', '경기·인천', 'obs'),
    ('03750ff6-6222-4672-8817-864830fac0eb', 'Arirang Radio', '외국어 방송', '전국', None),
    ('0cbefa4e-77f0-4b98-bfdf-37a32aeb0c8b', '부산영어방송', '외국어 방송', '부산', None),
    ('1c5e70a7-491a-455a-b1b3-48f4b8241155', '마포FM', '공동체 라디오', '서울', None),
    ('7702bb1f-26bf-4df6-9209-5f10fb847058', '수원FM', '공동체 라디오', '경기·인천', None),
    ('4edaf384-7c48-4852-a390-c879e2fc41aa', '성서공동체FM', '공동체 라디오', '대구', None),
    ('1a512cf7-f77c-49c0-b42d-4e3db0656b6a', '전주FM', '공동체 라디오', '전북', None),
    ('2e7e7eae-ce9e-4d5c-80c4-1304940b8f3c', 'AFN 험프리스', 'AFN', '경기·인천', None),
    ('1c684bdc-4595-409b-8899-9f438712e8e4', 'AFN 대구', 'AFN', '대구', None),
    ('9e88147f-5156-4956-ac33-9745300ee703', 'AFN 군산', 'AFN', '전북', None),
    ('67a42dc7-b4b2-40b8-9142-aabb2305d96f', '라디오한국 (시애틀)', '해외 한국어 방송', '해외', None),
]

ask = urllib.request.Request('https://de1.api.radio-browser.info/json/stations/byuuid?' + urllib.parse.urlencode({'uuids': ','.join(p[0] for p in PICKED)}), headers={'User-Agent': 'radio-list-builder/1.0'})
found = {s['stationuuid']: s for s in json.load(urllib.request.urlopen(ask, timeout=30))}
rows = []
for id, name, group, region, schedule in PICKED:
    if id not in found: print('목록에서 사라짐:', name); continue
    if not found[id]['lastcheckok']: print('Radio Browser 가 열지 못한다고 함:', name)
    rows.append({'name': name, 'group': group, 'region': region, 'url': found[id]['url'], 'schedule': schedule, 'source': id})
here = pathlib.Path(__file__).parent
(here / 'stations.json').write_text('[\n' + ',\n'.join('  ' + json.dumps({k: v for k, v in r.items() if v}, ensure_ascii=False) for r in rows) + '\n]\n', encoding='utf-8', newline='\n')
print(len(rows), '개')
