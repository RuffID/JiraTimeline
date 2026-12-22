# Интеграции

Реализовать контракты Application без ссылки на хост. Клиенты регистрирует JiraRegistration, адаптеры PostgreSQL и обслуживание — StorageRegistration. Настройки передаёт хост.

[Storage](Storage/AGENTS.md) обслуживает PostgreSQL. [Jira](Jira/AGENTS.md) только читает облачный API. Сетевые вызовы завершаются до начала транзакции.
