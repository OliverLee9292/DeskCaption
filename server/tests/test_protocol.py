"""What docs/protocol.md promises, spoken by a client that knows nothing of the server's inside."""

import re
import time
from typing import Any

import pytest
from starlette.testclient import WebSocketTestSession

from deskcaption_server import __version__, app, certificates, sessions
from deskcaption_server.config import Config
from deskcaption_server.invites import Invites, encode
from deskcaption_server.metrics import Delay, Metrics
from deskcaption_server.speech import Transcript

from .conftest import HELLO, Client, FakeEngine, FakeLlama, LoudIsSpeech, silence, speech


def say(ws: WebSocketTestSession, *pauses: float) -> None:
    for pause in pauses or (1,):
        ws.send_bytes(speech(2) + silence(pause))


def refusal(ws: WebSocketTestSession) -> tuple[Any, int]:
    message = ws.receive()
    if message["type"] == "websocket.send":
        text, message = message["text"], ws.receive()
    else:
        text = None
    return text, message["code"]


def wait(condition: Any) -> None:
    until = time.monotonic() + 5
    while not condition():
        assert time.monotonic() < until
        time.sleep(0.005)


def test_captions_and_translation(client: Client, engine: FakeEngine, llama: FakeLlama) -> None:
    engine.answers = [Transcript("Stocks rose.", "en"), Transcript("Bonds fell.", "en")]
    ws = client.hello()
    assert ws.receive_json() == {"type": "ready", "server_version": __version__, "target": "ko"}
    say(ws)
    final = ws.receive_json()
    assert 1.9 < final.pop("seconds") < 2.1  # without the pause that ended it
    assert 0.5 <= final.pop("ago") < 30  # with it
    assert final == {"type": "final", "id": 1, "text": "Stocks rose.", "lang": "en"}
    assert ws.receive_json() == {"type": "translation", "ids": [1], "text": "[Stocks rose.]", "same": False, "seq": 1}
    say(ws)
    assert ws.receive_json()["id"] == 2
    assert ws.receive_json()["ids"] == [2]
    assert "into natural Korean" in llama.bodies[0]["messages"][0]["content"]
    assert "Context" in llama.bodies[1]["messages"][1]["content"]


def test_apps_before_1_0_3_do_not_send_translate_and_want_it(client: Client) -> None:
    ws = client.open()
    ws.send_json({k: v for k, v in HELLO.items() if k != "translate"})
    ws.receive_json()
    say(ws)
    assert [ws.receive_json()["type"] for _ in range(2)] == ["final", "translation"]


def test_transcript_only_and_the_mode_message(client: Client) -> None:
    ws = client.ready(translate=False)
    say(ws, 1, 1)
    assert [ws.receive_json()["type"] for _ in range(2)] == ["final", "final"]
    ws.send_json({"type": "mode", "translate": True, "target": "ja"})
    say(ws)
    assert [ws.receive_json()["type"] for _ in range(2)] == ["final", "translation"]
    ws.send_json({"type": "mode", "translate": False})
    say(ws, 1, 1)
    assert [ws.receive_json()["type"] for _ in range(2)] == ["final", "final"]


def test_the_client_chooses_the_language(client: Client, llama: FakeLlama) -> None:
    ws = client.hello(target="fr")
    assert ws.receive_json()["target"] == "fr"
    say(ws)
    ws.receive_json(), ws.receive_json()
    assert "French" in llama.bodies[0]["messages"][0]["content"]


@pytest.mark.parametrize("target", ["xx", 5, None, ["ko"]])
def test_an_unknown_language_leaves_the_servers_own(client: Client, target: Any) -> None:
    assert client.hello(target=target).receive_json()["target"] == "ko"


def test_speech_in_the_target_language_is_not_translated(client: Client, engine: FakeEngine, llama: FakeLlama) -> None:
    engine.answers = [Transcript("안녕하세요.", "ko")]
    ws = client.ready()
    say(ws)
    assert ws.receive_json()["lang"] == "ko"
    assert ws.receive_json() == {"type": "translation", "ids": [1], "text": "안녕하세요.", "same": True, "seq": 1}
    assert not llama.bodies


def test_fragments_are_translated_again_with_what_follows(client: Client, engine: FakeEngine) -> None:
    engine.answers = [Transcript("The rate was", "en"), Transcript("two percent.", "en"), Transcript("Good.", "en")]
    ws = client.ready()
    found = []
    for _ in range(3):  # one at a time, so each fragment is translated before the next one arrives
        say(ws)
        found += [ws.receive_json(), ws.receive_json()]
    translations = [m for m in found if m["type"] == "translation"]
    assert [(m["ids"], m["seq"]) for m in translations] == [([1], 1), ([1, 2], 2), ([3], 3)]
    assert translations[1]["text"] == "[The rate was two percent.]"


def test_a_fragment_in_another_language_ends_the_one_before(client: Client, engine: FakeEngine) -> None:
    engine.answers = [Transcript("The rate was", "en"), Transcript("La tasa", "es"), Transcript("two percent.", "en")]
    ws = client.ready()
    found = []
    for _ in range(3):
        say(ws)
        found += [ws.receive_json(), ws.receive_json()]
    assert [m["ids"] for m in found if m["type"] == "translation"] == [[1], [2], [3]]


def test_a_long_pause_separates_fragments(client: Client, engine: FakeEngine) -> None:
    engine.answers = [Transcript("The rate was", "en"), Transcript("two percent.", "en")]
    ws = client.ready()
    say(ws, 6, 1)
    found = [ws.receive_json() for _ in range(4)]
    assert [m["ids"] for m in found if m["type"] == "translation"] == [[1], [2]]


def test_live_lines(config: Config, engine: FakeEngine, llama: FakeLlama) -> None:
    config.interim_sec = 0.5
    with Client(app.create_app(config, engine=engine, llama=llama, new_detector=lambda: lambda w: float(abs(w).mean() > 0.1))) as client:  # type: ignore[arg-type]
        ws = client.ready()
        ws.send_bytes(speech(2))
        assert ws.receive_json() == {"type": "interim", "id": 1, "text": "so far"}


def test_the_language_of_short_sentences_is_not_guessed_again(client: Client, engine: FakeEngine) -> None:
    ws = client.ready(translate=False)
    for seconds in (3, 3, 1, 3):
        ws.send_bytes(speech(seconds) + silence(1))
        ws.receive_json()
    assert [language for _, language, _ in engine.calls] == [None, None, "en", None]


def test_a_doubtful_language_is_not_taken_for_the_language_to_translate_into(config: Config, engine: FakeEngine, llama: FakeLlama) -> None:
    config.target_language_code = "en"
    config.target_language = "English"
    engine.answers = [Transcript("Guten Morgen.", "de", 0.4), Transcript("Guten Morgen.", "de", 0.9)]
    with Client(app.create_app(config, engine=engine, llama=llama, new_detector=LoudIsSpeech)) as client:  # type: ignore[arg-type]
        ws = client.ready()
        for language in (None, "de"):
            say(ws)
            assert ws.receive_json()["lang"] == language
            assert ws.receive_json()["same"] is False


def test_nothing_that_was_said_and_no_token_is_in_the_log(
    config: Config, client: Client, engine: FakeEngine, llama: FakeLlama, caplog: pytest.LogCaptureFixture
) -> None:
    caplog.set_level("DEBUG")
    _, right = Invites(config.data).create("Kim")
    wrong = "wr0ng-" * 7
    engine.answers = [Transcript("Marzipan is ready.", "en"), RuntimeError("no memory"), Transcript("Marzipan again.", "en")]
    ws = client.ready(token=right)
    say(ws)
    assert [ws.receive_json()["type"] for _ in range(2)] == ["final", "translation"]
    say(ws)
    assert ws.receive_json()["text"] == ""
    ws.receive_json()
    llama.problem = RuntimeError("gone")
    say(ws)
    assert [ws.receive_json()["type"] for _ in range(2)] == ["final", "error"]
    ws.send_text("Marzipan, not JSON")
    refusal(client.hello(token=wrong))
    wait(lambda: "refused a wrong token" in caplog.text)
    assert "lat client=PC-1" in caplog.text
    for secret in ("Marzipan", right, wrong):
        assert not [r.getMessage() for r in caplog.records if r.name.startswith("deskcaption") and secret in r.getMessage()]


def test_a_sentence_that_fails_is_reported(client: Client, engine: FakeEngine) -> None:
    engine.answers = [RuntimeError("no memory")]
    ws = client.ready()
    say(ws)
    assert ws.receive_json()["text"] == ""
    assert ws.receive_json() == {"type": "notice", "code": "skipped", "what": "speech"}


def test_captions_continue_without_the_translator(client: Client, llama: FakeLlama) -> None:
    llama.problem = RuntimeError("gone")
    ws = client.ready()
    say(ws, 1, 1)
    types = sorted(ws.receive_json()["type"] for _ in range(4))
    assert types == ["error", "error", "final", "final"]


def test_a_sleeping_translator_is_woken_when_translation_is_switched_on(client: Client, llama: FakeLlama) -> None:
    ws = client.ready(translate=False)
    llama.awake = False
    ws.send_json({"type": "mode", "translate": True})
    assert ws.receive_json() == {"type": "notice", "code": "loading", "what": "translation"}
    assert ws.receive_json() == {"type": "notice", "code": "ready", "what": "translation"}
    assert llama.awake


def test_a_translator_far_behind_skips_the_oldest(client: Client, engine: FakeEngine, llama: FakeLlama) -> None:
    import asyncio

    held = asyncio.Event()
    answer = llama.post

    async def slow(body: Any, limit: float = 0) -> Any:
        await held.wait()
        return await answer(body)

    llama.post = slow  # type: ignore[method-assign]
    ws = client.ready()
    count = sessions.MOST_UNTRANSLATED + 3
    say(ws, *[1] * count)
    found = [ws.receive_json() for _ in range(count + 2)]
    assert [m["type"] for m in found].count("final") == count
    assert [m for m in found if m["type"] != "final"] == [{"type": "notice", "code": "skipped", "what": "translation"}] * 2
    client.portal.call(held.set)  # type: ignore[union-attr]
    assert ws.receive_json()["ids"] == [1]
    assert ws.receive_json()["ids"] == [4]


# ---------------- who may connect ----------------


def test_a_wrong_token(client: Client) -> None:
    text, code = refusal(client.hello(token="wrong"))
    assert '"code": "auth"' in text
    assert code == 4001


@pytest.mark.parametrize("token", [None, 5, "", [], {"a": 1}, "\ud800"])
def test_a_malformed_token(client: Client, token: Any) -> None:
    assert refusal(client.hello(token=token))[1] == 4001


def test_an_empty_shared_token_lets_nobody_in(config: Config, engine: FakeEngine, llama: FakeLlama) -> None:
    with Client(app.create_app(config.save(token=""), engine=engine, llama=llama)) as client:  # type: ignore[arg-type]
        assert refusal(client.hello(token=""))[1] == 4001


def test_invites_and_revoking(client: Client, config: Config, monkeypatch: pytest.MonkeyPatch) -> None:
    invites = Invites(config.data)
    _, token = invites.create("Kim")
    ws, other = client.ready(token=token), client.ready()
    invites.revoke("Kim")
    text, code = refusal(ws)  # within two seconds
    assert '"code": "auth"' in text
    assert code == 4001
    say(other)
    assert other.receive_json()["type"] == "final"
    assert next(i.seen for i in Invites(config.data, "shared").list() if i.name == "shared token")


def test_a_damaged_list_of_invites_keeps_the_known_ones(client: Client, config: Config, caplog: pytest.LogCaptureFixture) -> None:
    _, token = Invites(config.data).create("Kim")
    client.ready(token=token)
    (config.data / "invites.json").write_text("{", encoding="utf-8")
    client.ready(token=token)
    assert "damaged" in caplog.text


def test_the_server_is_full(client: Client, config: Config) -> None:
    config.max_sessions = 1
    first = client.ready()
    text, code = refusal(client.hello())
    assert '"code": "busy"' in text
    assert code == 4002
    first.close()
    wait(lambda: not client.server.sessions)
    client.ready()


@pytest.mark.parametrize("hello", ["", "[]", "5", "nonsense", "[" * 4000, '{"token": "' + "x" * 5000 + '"}', b"\x00" * 100])
def test_a_malformed_hello_closes_the_connection(client: Client, hello: str | bytes) -> None:
    ws = client.open()
    ws.send_bytes(hello) if isinstance(hello, bytes) else ws.send_text(hello)
    assert refusal(ws) == (None, 4000)


def test_a_silent_stranger_is_disconnected(client: Client, monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setattr(app, "HELLO_LIMIT", 0.05)
    ws = client.open()
    assert refusal(ws)[1] == 4000


def test_malformed_messages_after_the_hello_change_nothing(client: Client) -> None:
    ws = client.ready()
    for junk in ("", "[]", "{", '{"type": "mode"}', '{"type": 5}', '{"type": "mode", "target": {}}', "x" * 100_000):
        ws.send_text(junk)
    ws.send_bytes(b"")
    ws.send_bytes(b"\x01")
    say(ws)
    assert [ws.receive_json()["type"] for _ in range(2)] == ["final", "translation"]


def test_an_old_app_that_keeps_trying_is_slowed_down_and_disturbs_nobody(client: Client, monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setattr(app, "SLOW_ANSWER", 0.5)
    for _ in range(app.BAD_TOKENS):
        assert refusal(client.hello(token="old"))[1] == 4001
    old = client.hello(token="old")
    begun = time.monotonic()
    client.ready()  # another app with a good token at the same address
    assert time.monotonic() - begun < 0.4
    text, code = refusal(old)
    assert time.monotonic() - begun > 0.3
    assert '"code": "auth"' in text and code == 4001  # not "busy": waiting does not help, a new invite does


def test_wrong_tokens() -> None:
    now = [0.0]
    wrong = app.WrongTokens(lambda: now[0])
    assert [wrong.wait("a") for _ in range(app.BAD_TOKENS)] == [0] * app.BAD_TOKENS
    assert wrong.wait("a") == app.SLOW_ANSWER
    assert not wrong.wait("b")
    now[0] = 61
    assert not wrong.wait("a")
    for i in range(10_050):
        wrong.wait(str(i))
    assert len(wrong._times) == 10_000


def test_a_name_cannot_forge_log_lines(client: Client, caplog: pytest.LogCaptureFixture) -> None:
    caplog.set_level("INFO", "deskcaption")
    client.ready(client="PC\n2026 INFO fake", app_version="1\r\n2")
    line = next(r.getMessage() for r in caplog.records if r.getMessage().startswith("connect"))
    assert "\n" not in line and "\r" not in line


# ---------------- a client that does not read ----------------


def test_old_live_lines_are_not_sent_and_a_full_outbox_ends_the_connection(config: Config) -> None:
    from types import SimpleNamespace

    quiet: Any = SimpleNamespace(notice=None, awake=True)
    s = sessions.Session(config, quiet, quiet, lambda w: 0.0, "pc", "key", Metrics())
    s.emit({"type": "interim", "text": "a"})
    s.emit({"type": "interim", "text": "a b"})
    s.emit({"type": "final"})
    assert [m.get("text") for m in s._outbox] == ["a b", None]
    for _ in range(sessions.MOST_UNSENT):
        s.emit({"type": "final"})
    assert s.closed.is_set()
    assert s.close_code == 4008


# ---------------- plain requests ----------------


def test_health(client: Client) -> None:
    client.ready()
    found = client.get("/health").json()
    assert found.pop("asr_busy_pct") >= 0
    assert found == {
        "ok": True,
        "sessions": 1,
        "asr_queue": 0,
        "speech_model_on_gpu": True,
        "translation_model_awake": True,
        "gpu_mem_mib": "123",
    }


def numbers(client: Client, token: str) -> dict[str, float]:
    answer = client.get("/metrics", headers={"Authorization": f"Bearer {token}"})
    assert answer.status_code == 200 and answer.headers["content-type"].startswith("text/plain; version=0.0.4")
    lines = answer.text.splitlines()
    for line in lines:  # the text format of Prometheus
        assert re.fullmatch(r'# (HELP|TYPE) deskcaption_\w+ .+|deskcaption_\w+(\{\w+="[\w.+]+"\})? [\d.e+]+', line), line
    return {name: float(number) for name, number in (line.rsplit(" ", 1) for line in lines if line[0] != "#")}


def test_metrics_count_what_happened(client: Client, config: Config, engine: FakeEngine, llama: FakeLlama) -> None:
    engine.answers = [Transcript("Stocks rose.", "en"), Transcript("", "en"), Transcript("Bonds fell.", "en")]
    ws = client.ready()
    say(ws)
    assert [ws.receive_json()["type"] for _ in range(2)] == ["final", "translation"]
    say(ws)
    ws.receive_json()
    llama.problem = RuntimeError("broken")
    say(ws)
    assert [ws.receive_json()["type"] for _ in range(2)] == ["final", "error"]
    refusal(client.hello(token="wrong"))
    found = numbers(client, "shared")
    assert found['deskcaption_sentences_total{result="text"}'] == 2
    assert found['deskcaption_sentences_total{result="nothing"}'] == 1
    assert found['deskcaption_translations_total{result="done"}'] == 1
    assert found['deskcaption_translations_total{result="failed"}'] == 1
    assert found['deskcaption_refused_total{reason="token"}'] == 1
    assert found["deskcaption_text_delay_seconds_count"] == found['deskcaption_text_delay_seconds_bucket{le="+Inf"}'] == 3
    assert found["deskcaption_translation_delay_seconds_count"] == 1
    assert (found["deskcaption_connections"], found["deskcaption_up"], found["deskcaption_gpu_memory_used_bytes"]) == (1, 1, 123 << 20)


def test_metrics_need_an_invite_that_is_not_revoked(client: Client, config: Config) -> None:
    for header in ({}, {"Authorization": "Bearer nonsense"}, {"Authorization": "shared-but-wrong"}):
        assert client.get("/metrics", headers=header).status_code == 401
    name, token = Invites(config.data).create("monitoring")
    assert numbers(client, token)["deskcaption_connections"] == 0
    certificates.create("127.0.0.1", config.certificate, config.key)
    assert numbers(client, encode(config, token, certificates.fingerprint(config.certificate)))
    Invites(config.data).revoke(name)
    assert client.get("/metrics", headers={"Authorization": f"Bearer {token}"}).status_code == 401


def test_delays_are_counted_in_every_bucket_above_them() -> None:
    delay = Delay()
    for seconds in (0.1, 0.5, 4, 99):
        delay.add(seconds)
    values = {labels or end: number for end, labels, number in delay.values()}
    assert (values['le="0.25"'], values['le="0.5"'], values['le="5"'], values['le="+Inf"']) == (1, 2, 3, 4)
    assert values["_sum"] == pytest.approx(103.6)


def test_app_version_and_download(client: Client, config: Config) -> None:
    assert client.get("/app/version").json() == {"version": "0"}
    assert client.get("/app/download").status_code == 404
    config.release.mkdir()
    (config.release / "version.json").write_text('\ufeff{"version": "2.0.0", "sha256": "AB", "note": "internal"}', encoding="utf-8")
    (config.release / "DeskCaption.exe").write_bytes(b"MZ")
    assert client.get("/app/version").json() == {"version": "2.0.0", "sha256": "AB"}
    assert client.get("/app/download").content == b"MZ"
    (config.release / "version.json").write_text("{", encoding="utf-8")
    assert client.get("/app/version").json() == {"version": "0"}


@pytest.mark.parametrize("path", ["/", "/docs", "/openapi.json", "/app/", "/app/download/../../config.json"])
def test_nothing_else_is_served(client: Client, path: str) -> None:
    assert client.get(path).status_code == 404


def test_the_server_starts_and_stops_its_parts(config: Config, engine: FakeEngine, llama: FakeLlama) -> None:
    llama.awake = False
    llama.problem = RuntimeError("no model")  # captions work without it
    with Client(app.create_app(config, engine=engine, llama=llama)) as client:  # type: ignore[arg-type]
        assert client.get("/health").json()["ok"]
    assert engine.events == ["load"]
    assert llama.stopped


def test_an_app_can_be_built_without_models(config: Config) -> None:
    assert app.create_app(config).routes
