from tether_monitor import datadict, schema


def test_every_column_event_and_meta_key_is_described():
    for file, cols in schema.HEADERS.items():
        for c in cols:
            assert datadict.describe(file, c)
    assert set(schema.EVENTS) <= set(datadict.EVENTS)
    assert set(schema.META_KEYS) <= set(datadict.META)


def test_render_mentions_every_file_and_event():
    text = datadict.render()
    for f in schema.HEADERS:
        assert f"`{f}`" in text
    for e in schema.EVENTS:
        assert f"| `{e}` |" in text
