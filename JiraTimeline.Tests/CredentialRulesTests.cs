using JiraTimeline.Application;
using JiraTimeline.Hosting;
using Xunit;

namespace JiraTimeline.Tests;

/// <summary>Проверяет границы реквизитов Bootstrap и локальных учётных записей сайта.</summary>
public class CredentialRulesTests
{
    /// <summary>Границы длины логина и пароля включаются в допустимый диапазон.</summary>
    [Theory]
    [InlineData(3, 8, false)]
    [InlineData(4, 8, true)]
    [InlineData(20, 100, true)]
    [InlineData(21, 100, false)]
    [InlineData(4, 7, false)]
    [InlineData(20, 101, false)]
    public void ChecksBootstrapLengths(int loginLength, int passwordLength, bool expected)
    {
        // Arrange
        BootstrapOptions options = new()
        {
            Login = new string('a', loginLength),
            Password = "Ab1!" + new string('x', passwordLength - 4)
        };

        // Act
        bool valid = options.IsValid();

        // Assert
        Assert.Equal(expected, valid);
    }

    /// <summary>Каждый класс символов обязателен, пробел не заменяет спецсимвол.</summary>
    [Theory]
    [InlineData("demo", "lowercase-only1!", false)]
    [InlineData("demo", "UPPERCASE-ONLY1!", false)]
    [InlineData("demo", "MissingDigitsHere!", false)]
    [InlineData("demo", "MissingSymbols123", false)]
    [InlineData("demo", "Just whitespace1", false)]
    [InlineData("demo", "Пароль1!", true)]
    [InlineData("demo", "OneTwo3+", true)]
    [InlineData("test123!", " Test123! ", false)]
    [InlineData("    ", "Example1!", false)]
    [InlineData(" abc", "Example1!", false)]
    [InlineData("abcd", "Abcdefg1", false)]
    [InlineData("abcd", "Abcdef1!", true)]
    public void ChecksBootstrapComposition(string login, string password, bool expected)
    {
        // Arrange
        BootstrapOptions options = new() { Login = login, Password = password };

        // Act
        bool valid = options.IsValid();

        // Assert
        Assert.Equal(expected, valid);
    }

    /// <summary>Нельзя присвоить логин другого пользователя, включая Bootstrap, даже при смене регистра.</summary>
    [Theory]
    [InlineData("alice", null, false)]
    [InlineData(" ALICE ", null, false)]
    [InlineData("Админ", null, false)]
    [InlineData("bob1", null, true)]
    [InlineData("Alice", "42", true)]
    [InlineData("bob1", "42", true)]
    [InlineData("АДМИН", "42", false)]
    [InlineData("Alice", "bootstrap", false)]
    public void ChecksLoginOwnership(string login, string? editingId, bool expected)
    {
        // Arrange
        (string Id, string Login)[] accounts = [("bootstrap", "админ"), ("42", "Alice")];

        // Act
        bool valid = AccountCredentialRules.IsValid(login, "Example1!", accounts, editingId);

        // Assert
        Assert.Equal(expected, valid);
    }
}
