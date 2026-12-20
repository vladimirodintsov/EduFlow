import hashlib
import hmac
import json
import secrets
import time

import httpx

from app.config import settings


class ApiClient:
    def __init__(self):
        self.client = httpx.AsyncClient(base_url=settings.api_base_url, timeout=10)
        if self.client.base_url.scheme != "https" or self.client.base_url.path != "/":
            raise ValueError("API_BASE_URL must be an HTTPS origin")

    async def post(self, kind, payload):
        key = settings.bot_key_file.read_bytes().strip()
        if len(key) < 32:
            raise ValueError("Invalid service key")
        path = "/internal/bot/" + kind
        body = json.dumps(payload, separators=(",", ":")).encode()
        timestamp, nonce = str(int(time.time())), secrets.token_hex(16)
        data = "\n".join(("POST", path, timestamp, nonce, hashlib.sha256(body).hexdigest()))
        response = await self.client.post(path, content=body, headers={
            "Content-Type": "application/json",
            "X-Time": timestamp,
            "X-Nonce": nonce,
            "X-Signature": hmac.digest(key, data.encode(), "sha256").hex(),
        })
        response.raise_for_status()
        return response.json()


api_client = ApiClient()
