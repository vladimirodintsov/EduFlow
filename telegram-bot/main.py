import asyncio
import logging

import httpx
from aiogram import Bot
from aiogram.exceptions import (
    TelegramAPIError, TelegramBadRequest, TelegramForbiddenError, TelegramRetryAfter,
)
from aiogram.types import InlineKeyboardButton, InlineKeyboardMarkup

from app.api_client import api_client
from app.config import settings
from app.dispatcher import build_dispatcher


async def poll(bot, dp):
    offset = None
    while True:
        try:
            updates = await bot.get_updates(offset=offset, timeout=20,
                                            allowed_updates=["message", "callback_query"])
            for update in updates:
                data = await dp.feed_update(bot, update)
                # Unsupported or unsafe events still need a durable rejection.
                payload = data if isinstance(data, dict) else {}
                ack = await api_client.post("updates", {"updateId": update.update_id, **payload})
                if (ack.get("updateId") != update.update_id
                        or ack.get("ack") not in ("accepted", "rejected")):
                    raise ValueError("Missing ack")
                offset = update.update_id + 1
        except (TelegramAPIError, httpx.HTTPError, OSError, ValueError):
            logging.warning("Polling paused before unconfirmed update")
            await asyncio.sleep(2)


async def deliver(bot, task):
    receipt = {"id": task["id"], "token": task["token"]}
    try:
        rows = [[InlineKeyboardButton(text=b["label"], callback_data=b["data"])]
                for b in task["buttons"]]
        markup = InlineKeyboardMarkup(inline_keyboard=rows) if rows else None
        await bot.send_message(task["chatId"], task["text"], reply_markup=markup, request_timeout=15)
        receipt["result"] = "sent"
    except TelegramRetryAfter as exc:
        receipt.update(result="limited", retryAfter=max(1, exc.retry_after))
    except TelegramForbiddenError:
        receipt["result"] = "blocked"
    except (TelegramBadRequest, ValueError):
        receipt["result"] = "failed"
    except (TelegramAPIError, OSError):
        receipt["result"] = "retry"

    # Retry the receipt only. A new claim after expiry is the server's decision.
    for delay in (1, 2, 4):
        try:
            await api_client.post("deliveries/ack", receipt)
            return
        except (httpx.HTTPError, OSError, ValueError) as exc:
            if isinstance(exc, httpx.HTTPStatusError) and exc.response.status_code == 409:
                return
            await asyncio.sleep(delay)
    logging.warning("Delivery receipt unconfirmed")


async def worker(bot):
    while True:
        try:
            tasks = await api_client.post("deliveries/claim", {})
            for task in tasks:
                await deliver(bot, task)
            if tasks:
                continue
        except (httpx.HTTPError, OSError, ValueError):
            logging.warning("Delivery service unavailable")
        await asyncio.sleep(1)


async def reminders():
    while True:
        try:
            await api_client.post("reminders", {})
        except (httpx.HTTPError, OSError, ValueError):
            logging.warning("Reminder service unavailable")
        await asyncio.sleep(60)


async def main():
    async with Bot(token=settings.bot_token) as bot, api_client.client:
        async with asyncio.TaskGroup() as group:
            group.create_task(reminders())
            group.create_task(worker(bot))
            group.create_task(poll(bot, build_dispatcher()))


if __name__ == "__main__":
    asyncio.run(main())
