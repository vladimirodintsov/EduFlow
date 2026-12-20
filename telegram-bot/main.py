import asyncio
import logging
from contextlib import suppress

import httpx
from aiogram import Bot
from aiogram.exceptions import TelegramAPIError

from app.api_client import api_client
from app.config import settings
from app.dispatcher import build_dispatcher


async def reminders(bot: Bot):
    while True:
        try:
            for item in await api_client.post("reminders", {}):
                try:
                    await bot.send_message(item["chatId"], item["text"])
                except TelegramAPIError:
                    logging.warning("Reminder delivery failed")
        except (httpx.HTTPError, OSError, ValueError):
            logging.warning("Reminder service unavailable")
        await asyncio.sleep(60)


async def main():
    bot = Bot(token=settings.bot_token)
    dp = build_dispatcher()
    task = asyncio.create_task(reminders(bot))
    try:
        await dp.start_polling(bot, handle_as_tasks=False, close_bot_session=False)
    finally:
        task.cancel()
        with suppress(asyncio.CancelledError):
            await task
        await api_client.client.aclose()
        await bot.session.close()


if __name__ == "__main__":
    asyncio.run(main())
