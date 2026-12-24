# Контракты внешних операций

Сценарии получают интерфейсы источников Jira, чтения и точечных изменений. Не возвращать IQueryable, типы EF, HTTP-ответы и секреты. Транзакционная публикация описана в [Publishing](../Publishing/AGENTS.md).

ICommentCache, IWebhookInbox и IReportStore представляют завершённые операции Application. Их реализации используют ICommentRepository, IWebhookStore и IReportQueries. Сохранение и транзакции запрашивать через IUnitOfWorkScope в той же области DI.
