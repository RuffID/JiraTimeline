# Сайт

[Dockerfile](Dockerfile) собирается из корня решения с [.dockerignore](../.dockerignore). При смене путей исходников, DLL и статики проверять состав контекста и публикации. Рабочие данные и доступы к реестру в образ не включать.

[Export](Export/AGENTS.md) формирует книгу Excel из отобранных данных отчёта.

При изменении рабочего файла в процессе применяется только проверенная пара Bootstrap. Новая версия данных видна после фиксации транзакции.

Program собирает приложение через [Hosting](Hosting/AGENTS.md). [Pages](Pages/AGENTS.md) обслуживает вход и отчёт через [Application](../JiraTimeline.Application/AGENTS.md). Ссылку на [Infrastructure](../JiraTimeline.Infrastructure/AGENTS.md) использовать при сборке зависимостей и подготовке узла. Конфигурация узла лежит вне публикации. Исходники клиентской части описаны в [wwwroot](wwwroot/AGENTS.md).
