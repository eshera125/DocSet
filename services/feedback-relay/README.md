# DocSet Feedback Relay

Минимальный HTTPS-сервис приёма обратной связи от DocSet Desktop.
Позволяет пользователям отправлять обращения и вложения без GitHub PAT и Google OAuth.

## Возможности
- `POST /api/feedback` — приём `multipart/form-data` (JSON `report`, опционально `description.md`, `diagnostics.json`, вложения), идемпотентность по UUID.
- `GET /api/feedback/{id}` — статус обращения (`open`/`closed`) и ссылка на Issue.
- `GET /healthz` — проверка живости.
- `POST /api/admin/cleanup` — ручной запуск очистки (если задан `ADMIN_TOKEN`).
- Фоновая очистка: удаляет локальные вложения у закрытых Issues старше `RETENTION_DAYS_CLOSED` (по умолчанию 30 дней).

## Переменные окружения
См. `.env.example`. Секреты (`GITHUB_TOKEN`, `ADMIN_TOKEN`) хранятся только на сервере в `.env` с правами `0600`.

## Быстрый запуск в Docker
```bash
cp .env.example .env
# заполнить GITHUB_TOKEN
chmod 600 .env
docker build -t docset-feedback-relay .
docker run -d --name docset-feedback-relay --restart unless-stopped \
  --env-file .env -p 127.0.0.1:8095:8095 \
  -v /var/lib/docset-feedback:/data docset-feedback-relay
```
Перед сервисом ставится nginx (certbot) или Caddy с HTTPS.
