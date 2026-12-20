from aiogram import Router
from aiogram.enums import ChatType
from aiogram.filters import CommandStart, CommandObject
from aiogram.types import CallbackQuery, InlineKeyboardButton, InlineKeyboardMarkup, Message, Update
import httpx

from app.api_client import api_client

router = Router(name="start")


async def show(message: Message, sender: int, update: Update, action: str):
    if message.chat.type != ChatType.PRIVATE or message.chat.id != sender:
        return
    try:
        screen = await api_client.post("update", {
            "updateId": update.update_id, "chatId": message.chat.id,
            "fromId": sender, "action": action,
        })
    except (httpx.HTTPError, OSError, ValueError):
        await message.answer("Нет связи с EduFlow. Проверьте статус через /start.")
        return
    rows = [[InlineKeyboardButton(text=b["label"], callback_data=b["data"])]
            for b in screen["buttons"]]
    await message.answer(screen["text"], reply_markup=InlineKeyboardMarkup(inline_keyboard=rows) if rows else None)


@router.message(CommandStart())
async def start(message: Message, command: CommandObject, event_update: Update):
    if message.from_user and not message.from_user.is_bot:
        action = command.args or "start"
        await show(message, message.from_user.id, event_update,
                   action if action.startswith("inv_") else "start")


@router.callback_query()
async def callback(query: CallbackQuery, event_update: Update):
    await query.answer()
    if (isinstance(query.message, Message) and query.data and not query.from_user.is_bot
            and query.message.from_user and query.message.from_user.id == query.bot.id
            and not query.data.startswith("inv_")):
        await show(query.message, query.from_user.id, event_update, query.data)
