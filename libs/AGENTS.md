# Бинарные зависимости

Общий комплект DLL подключают Infrastructure, сайт и тестовые проекты. Domain и Application не импортируют зависимости адаптеров.

Ссылки на DLL задаёт JiraTimeline.Dependencies.props. Базовую EFCoreLibrary и модули Maintenance и Maintenance.PostgreSql обновлять из одной Release-сборки PostgreSQL-проекта библиотеки для net10.0. Сверять зависимости EF Core и Npgsql у приложения, проверять копирование DLL в результат сборки. Исходные проекты библиотек в решение не включать.
