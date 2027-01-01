"""Keep only static game fields on screens containing live player news and ranks."""

ROUTES = {"/carnival_index", "/carnival_reward"}
ITEM = "id item_id item_type name description image_url image_name"
STAGE = ("id quest_id difficulty_id stage_id story_id stage_name episode_desc "
         "battle_max_wave stage_banner banner_image_url image_name")
EVENT = ("mission_category mission_category_daily logo_image_url mainvisual_image_url "
         "start_date end_date exchange_open_flg bonus_character_flg")


def _fields(row, spec):
    if not isinstance(row, dict):
        raise ValueError("unknown carnival row")
    return {k: row[k] for k in spec.split() if k in row and type(row[k]) in (str, int, bool)}


def _rows(data, project):
    if data is None:
        return []
    if isinstance(data, dict) and all(str(k).isdigit() for k in data):
        data = list(data.values())
    if not isinstance(data, list):
        raise ValueError("unknown carnival list")
    return [project(row) for row in data]


def _item(row):
    return _fields(row, ITEM)


def _reward(row):
    result = _fields(row, ITEM + " challenge_id reward_rank reward_rank_text")
    if "item_list" in row:
        result["item_list"] = _rows(row["item_list"], _item)
    return result


def project(endpoint, payload):
    if endpoint == "/carnival_reward":
        block = payload["carnival_reward"]
        return {"carnival_reward": {
            key: _rows(block[key], _reward)
            for key in ("reward_item", "reward_ranking", "reward_A", "reward_B",
                        "reward_win", "reward_lose") if key in block
        }}
    if endpoint != "/carnival_index":
        raise ValueError("not a carnival route")
    block = payload["carnival_canvas"]
    teams = _fields(block, "nameA nameB image_urlA image_urlB")
    for key in ("itemA1", "itemA2", "itemA3", "itemB1", "itemB2", "itemB3"):
        if isinstance(block.get(key), dict):
            teams[key] = _item(block[key])
    canvas = payload["event_quest_canvas"]
    event = _fields(canvas, EVENT)
    event["quest_list"] = _rows(canvas["quest_list"], lambda x: _fields(x, STAGE))
    event["event_item_list"] = _rows(canvas.get("event_item_list"), _item)
    help_urls = payload.get("help") or []
    if isinstance(help_urls, str):
        help_urls = [help_urls]
    return dict(carnival_canvas=teams, event_quest_canvas=event,
                help=[s for s in help_urls if isinstance(s, str) and s.startswith("https://")])
