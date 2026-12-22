# Бинарные зависимости

Сайт и тесты используют JiraTimeline.Dependencies.props. Базовую EFCoreLibrary и модули Maintenance и Maintenance.PostgreSql обновлять из одной Release-сборки PostgreSQL-проекта библиотеки для net10.0. Сверять зависимости EF Core и Npgsql у приложения, проверять копирование DLL в результат сборки. Исходные проекты библиотек в решение не включать.
