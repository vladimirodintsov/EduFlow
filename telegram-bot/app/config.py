from pathlib import Path

from pydantic_settings import BaseSettings, SettingsConfigDict


class Settings(BaseSettings):
    bot_token: str
    api_base_url: str = "https://localhost:5001"
    bot_key_file: Path
    model_config = SettingsConfigDict(env_file=".env")


settings = Settings()
