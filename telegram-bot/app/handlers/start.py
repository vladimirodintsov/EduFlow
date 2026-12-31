from contextlib import suppress

from aiogram import Router
from aiogram.enums import ChatType
from aiogram.exceptions import TelegramAPIError
from aiogram.filters import CommandStart, CommandObject
from aiogram.types import CallbackQuery, Message

router = Router(name="start")


def private(message: Message, sender: int, action: str):
    if message.chat.type == ChatType.PRIVATE and message.chat.id == sender and len(action) <= 64:
        return {"chatId": sender, "fromId": sender, "action": action}


@router.message(CommandStart())
async def start(message: Message, command: CommandObject):
    if message.from_user and not message.from_user.is_bot:
        action = command.args or "start"
        return private(message, message.from_user.id, action if action.startswith("inv_") else "start")


@router.callback_query()
async def callback(query: CallbackQuery):
    with suppress(TelegramAPIError, OSError):
        await query.answer()
    if (isinstance(query.message, Message) and query.data and not query.from_user.is_bot
            and query.message.from_user and query.message.from_user.id == query.bot.id
            and not query.data.startswith("inv_")):
        return private(query.message, query.from_user.id, query.data)
