#!/usr/bin/env python3
"""Проверки A6 на временном кластере, который создаёт scripts/codex/check.sh."""
import json
import os
import ssl
import subprocess
import sys
import urllib.request
from datetime import date, datetime, timedelta
from http.cookies import SimpleCookie
from urllib.parse import urlsplit

API = os.environ["API"]
cluster = os.environ["SMOKE_CLUSTER"]
checks = os.environ["SMOKE_CHECKS"]
assert urlsplit(API).scheme == "https" and urlsplit(API).hostname == "127.0.0.1"
tls = ssl.create_default_context(cafile=os.path.join(cluster, "api.crt"))
assert os.path.isfile(os.path.join(cluster, "db", "postmaster.pid"))

OWNER = {}
cookies = SimpleCookie()
CHAT_ID = 777001

passed, failed = 0, 0


def req(method, path, headers, data=None):
    body = json.dumps(data).encode() if data is not None else None
    r = urllib.request.Request(API + path, data=body, method=method,
                               headers={**headers, "Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(r, context=tls, timeout=15) as resp:
            for cookie in resp.headers.get_all("Set-Cookie", []):
                cookies.load(cookie)
            return resp.status, json.loads(resp.read().decode() or "null")
    except urllib.error.HTTPError as e:
        raw = e.read().decode()
        try:
            return e.code, json.loads(raw)
        except Exception:
            return e.code, {"raw": raw[:300]}


def check(name, cond, detail=""):
    global passed, failed
    if cond:
        passed += 1
        print(f"PASS  {name}")
    else:
        failed += 1
        print(f"FAIL  {name}  {detail}")


def expect(name, code, body, want):
    check(name, code == want, f"[got {code}] {json.dumps(body, ensure_ascii=False)[:200]}")
    return body if code == want else {}


def job(command, data=None):
    payload = json.dumps({"command": command, "data": data})
    completed = subprocess.run(["dotnet", checks, cluster, "smoke-job"], input=payload,
                               check=True, capture_output=True, text=True)
    response = json.loads(completed.stdout)
    return response["status"], response["body"]


def csrf():
    OWNER["Cookie"] = "; ".join(f"{cookie.key}={cookie.value}" for cookie in cookies.values())
    status, body = req("GET", "/api/v1/auth/csrf", OWNER)
    if status != 200:
        sys.exit("Smoke CSRF initialization failed")
    OWNER.update({"Cookie": "; ".join(f"{cookie.key}={cookie.value}" for cookie in cookies.values()),
                  "Origin": "https://localhost", "X-CSRF-Token": body["token"]})


def setup_workspace():
    csrf()
    status, _ = req("POST", "/api/v1/auth/login", OWNER,
                    {"email": "smoke@example.test", "password": "synthetic smoke purple moon"})
    if status != 204:
        sys.exit(f"Smoke login failed ({status})")
    csrf()
    status, _ = req("POST", "/api/v1/workspaces/become-teacher", OWNER, {"name": "Smoke Owner"})
    if status != 200:
        sys.exit(f"Smoke workspace onboarding failed ({status})")
    csrf()
    status, profile = req("GET", "/api/v1/me", OWNER)
    if status != 200:
        sys.exit(f"Smoke profile failed ({status})")
    OWNER["X-Workspace-Version"] = str(profile["workspaceVersion"])
    status, selected = req("POST", "/api/v1/session/workspace", OWNER,
                           {"membershipId": profile["memberships"][0]["membershipId"]})
    if status != 200:
        sys.exit(f"Smoke workspace selection failed ({status})")
    OWNER["X-Workspace-Version"] = str(selected["workspaceVersion"])


today = date.today()
monday = today - timedelta(days=today.weekday())
next_sunday = monday + timedelta(days=13)
tomorrow = today + timedelta(days=1)
# Отдельный слот через несколько дней, чтобы до него всегда было больше 2 часов.
future_slot_day = (today + timedelta(days=3)).weekday()
reminder_time = datetime.now() + timedelta(minutes=90)   # через 1.5ч, внутри окна 24ч
soon = reminder_time.strftime("%H:%M")

print("== 1. Авторизация ==")
c, b = req("GET", "/api/v1/students", {"X-Admin-Token": "wrong"})
expect("плохой admin-токен отклонён (401)", c, b, 401)
c, b = req("GET", "/api/bot/pending", {})
expect("старый Bot API закрыт (404)", c, b, 404)
setup_workspace()

print("== 2. Ученики: CRUD ==")
c, b = req("POST", "/api/v1/students", OWNER,
           {"name": "Иван Петров", "contact": "@ivan_p", "lessonPrice": 1200})
b = expect("создание ученика", c, b, 200)
sid = b.get("id", "0" * 32)
c, b = req("GET", "/api/v1/students", OWNER)
lst = expect("список учеников", c, b, 200)
check("ученик виден в списке", any(s["id"] == sid for s in lst))
c, b = req("PUT", f"/api/v1/students/{sid}", OWNER,
           {"lessonPrice": 1500, "cancellationRuleEnabled": True, "cancelCutoffHours": 2})
b = expect("правка ученика (правило отмен, cutoff=2ч)", c, b, 200)
check("цена обновлена до 1500", b.get("lessonPrice") == 1500, str(b))

print("== 3. Инвайт-ссылка ==")
c, b = job("create-invite", sid)
b = expect("выпуск инвайта", c, b, 200)
code = b.get("code", "")
check("есть ссылка t.me для бота", "t.me/" in b.get("botStartLink", ""), str(b))

print("== 4. Бот: активация инвайта (привязка чата) ==")
c, b = job("resolve-invite", {"chatId": CHAT_ID, "code": code})
expect("resolve-invite привязывает чат", c, b, 200)
c, b = job("resolve-invite", {"chatId": CHAT_ID, "code": code})
expect("повторная активация инвайта отклонена", c, b, 400)
c, b = req("GET", "/api/v1/students", OWNER)
stu = next((s for s in b if s["id"] == sid), {})
check("isLinked=true после привязки", stu.get("isLinked") is True, str(stu))

print("== 5. Недельный шаблон: слот ==")
c, b = req("POST", "/api/v1/slots", OWNER,
           {"dayOfWeek": future_slot_day, "startTime": "16:00", "durationMinutes": 60, "isBlocked": False})
b = expect("добавление слота", c, b, 200)
tid = b.get("id", "0" * 32)

print("== 6. Ученик выбирает слот -> заявка Pending ==")
c, b = job("request-slot",
           {"templateId": tid, "chatId": CHAT_ID, "note": "удобно по вторникам"})
b = expect("request-slot создаёт заявку", c, b, 200)
rid = b.get("requestId", "")
c, b = req("GET", "/api/v1/requests", OWNER)
lst = expect("список заявок (админ)", c, b, 200)
check("заявка видна преподавателю", any(r["lessonId"] == rid for r in lst), str(lst))

print("== 7. Согласование заявки ==")
c, b = req("PUT", f"/api/v1/requests/{rid}?approve=true", OWNER)
b = expect("approve", c, b, 200)
check("статус стал Confirmed (2)", b.get("status") == 2, str(b))
c, b = req("PUT", f"/api/v1/requests/{rid}?approve=true", OWNER)
expect("повторное решение отклонено", c, b, 400)

print("== 8. Очередь напоминаний ==")
c, b = req("POST", "/api/v1/lessons", OWNER,
           {"studentId": sid, "date": reminder_time.date().isoformat(), "startTime": soon,
            "durationMinutes": 30, "recurrence": 0})
reminder_id = expect("создание урока в 24ч-окне из админки", c, b, 200).get("id")
c, b = job("reminders")
rems = expect("reminders внутри явного контекста задания", c, b, 200)
rm = next((r for r in rems if r["lessonId"] == reminder_id), {})
check("напоминание за 24ч стоит в очереди для чата ученика", rm.get("hoursBefore") == 24, str(rm))
check("в напоминании правильный chat_id ученика", rm.get("chatId") == CHAT_ID, str(rm))
c, b = job("reminder-sent", {"lessonId": reminder_id, "hoursBefore": 24})
expect("ack напоминания (reminder-sent)", c, b, 200)
c, b = job("reminders")
check("после ack напоминание не дублируется", c == 200 and all(r["lessonId"] != reminder_id for r in b))

print("== 9. Правило отмен ==")
# 9a. Урок меньше чем через час (< cutoff=2ч) -> отмена блокируется правилом.
soon2 = (datetime.now() + timedelta(minutes=45)).strftime("%H:%M")  # < cutoff=2ч -> отмена блокируется
d2 = (datetime.now() + timedelta(minutes=45)).date().isoformat()
c, b = req("POST", "/api/v1/lessons", OWNER,
           {"studentId": sid, "date": d2, "startTime": soon2,
            "durationMinutes": 30, "recurrence": 0})
b = expect("создание урока внутри 2ч-порога", c, b, 200)
near_id = b.get("id", "")
c, b = job("cancel-lesson",
           {"lessonId": near_id, "chatId": CHAT_ID, "reason": "слишком поздно"})
expect("правило отмен блокирует отмену позже cutoff (400)", c, b, 400)
check("текст ошибки содержит порог 2 ч", "2 ч" in str(b.get("error", "")), str(b))

# 9b. Согласованный слот через несколько дней вне двухчасового порога.
c, b = job("cancel-lesson",
           {"lessonId": rid, "chatId": CHAT_ID, "reason": "заболел"})
b = expect("отмена вне порога разрешена", c, b, 200)
check("статус стал Cancelled (4)", b.get("status") == 4, str(b))
check("зафиксирован инициатор student", b.get("cancelledBy") == "student", str(b))

c, b = job("cancel-lesson",
           {"lessonId": near_id, "chatId": 999999, "reason": "hack"})
check("чужой чат не может отменить урок", c == 400 and "другому ученику" in b.get("error", ""), str(b))

print("== 10. Drag&Drop-перенос + конфликты ==")
c, b = req("POST", "/api/v1/lessons", OWNER,
           {"studentId": sid, "date": tomorrow.isoformat(), "startTime": "19:00",
            "durationMinutes": 60, "recurrence": 0})
b = expect("создание переносимого урока", c, b, 200)
lid = b.get("id", "0" * 32)
c, b = req("PUT", f"/api/v1/lessons/{lid}", OWNER,
           {"date": next_sunday.isoformat(), "startTime": "11:00"})
b = expect("reschedule (drag&drop)", c, b, 200)
check("дата перенесена", b.get("date") == next_sunday.isoformat(), str(b))
c, b = req("POST", "/api/v1/lessons", OWNER,
           {"studentId": sid, "date": next_sunday.isoformat(), "startTime": "11:30",
            "durationMinutes": 60, "recurrence": 0})
expect("конфликт по времени отклонён", c, b, 400)

print("== 11. Завершение, дайджест, недельная сетка ==")
c, b = req("PUT", f"/api/v1/lessons/{lid}/complete", OWNER)
b = expect("отметка 'проведено'", c, b, 200)
check("статус Completed (3)", b.get("status") == 3, str(b))
c, b = job("link-tutor", 111)
expect("привязка чата преподавателя", c, b, 200)
c, b = job("digest")
b = expect("дайджест дня для преподавателя", c, b, 200)
check("tutorChatId в дайджесте", b.get("tutorChatId") == 111, str(b)[:120])
c, b = job("my-lessons", CHAT_ID)
expect("my-lessons ученика", c, b, 200)
check("у ученика есть предстоящие уроки", len(b) >= 1, str(b)[:200])
c, b = req("GET", f"/api/v1/lessons?from={monday.isoformat()}&to={next_sunday.isoformat()}", OWNER)
week = expect("недельная сетка (admin)", c, b, 200)
check("в сетке есть уроки обеих недель", len(week) >= 3, f"count={len(week)}")
c, b = req("GET", "/api/v1/settings", OWNER)
expect("settings", c, b, 200)

print("== 12. Еженедельные занятия (Weekly) ==")
c, b = req("POST", "/api/v1/lessons", OWNER,
           {"studentId": sid, "date": (monday + timedelta(days=7)).isoformat(), "startTime": "17:00",
            "durationMinutes": 45, "recurrence": 1, "repeatUntil": (monday + timedelta(days=35)).isoformat()})
b = expect("создание weekly-цепочки", c, b, 200)
wid = b.get("id", "")
c, b = req("GET", f"/api/v1/lessons?from={monday.isoformat()}&to={(monday + timedelta(days=40)).isoformat()}", OWNER)
weekly = [l for l in b if l["studentName"] == "Иван Петров" and l["startTime"] == "17:00"]
check("генерация расписания: >=4 недельных урока", len(weekly) >= 4, f"count={len(weekly)}")

before = {l["id"]: l["status"] for l in b if l["studentId"] == sid}
print("== 13. Архивирование ==")
c, b = req("DELETE", f"/api/v1/students/{sid}", OWNER)
expect("архивирование ученика", c, b, 200)
c, b = req("DELETE", f"/api/v1/slots/{tid}", OWNER)
expect("архивирование слота", c, b, 200)
c, b = req("GET", f"/api/v1/lessons?from={monday.isoformat()}&to={(monday + timedelta(days=40)).isoformat()}", OWNER)
# A3 сохраняет историю, из активного расписания уходят только открытые записи.
after = {l["id"]: l["status"] for l in b if l["studentId"] == sid}
check("история сохранена, будущие занятия отменены",
      c == 200 and lid in before and wid in before and
      after == {key: status if status in (3, 4) else 4 for key, status in before.items()}, str(after))
c, b = req("GET", "/api/v1/students", OWNER)
check("архивный ученик скрыт", c == 200 and all(s["id"] != sid for s in b))
c, b = req("GET", "/api/v1/slots", OWNER)
check("архивный шаблон скрыт", c == 200 and all(s["id"] != tid for s in b))
c, b = job("my-lessons", CHAT_ID)
check("бот не показывает занятия архивного ученика", c == 200 and b == [])

print(f"\nRESULT: PASS={passed} FAIL={failed}")
sys.exit(0 if failed == 0 else 1)
