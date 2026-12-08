using AstroHybrid.App.ViewModels;
using Xunit;

namespace AstroHybrid.App.Tests
{
    public class NavigationCommandTests
    {
        [Theory]
        [InlineData("Installation",LauncherPage.Installation)]
        [InlineData("GraphicsSettings",LauncherPage.GraphicsSettings)]
        [InlineData("Home",LauncherPage.Home)]
        public void XamlStringParameterActuallyNavigates(string parameter,LauncherPage expected)
        {
            var page=LauncherPage.Trophies;
            var command=new RelayCommand<LauncherPage>(value=>page=value);
            Assert.True(command.CanExecute(parameter));
            command.Execute(parameter);
            Assert.Equal(expected,page);
        }
        [Fact]
        public void InvalidParameterDoesNotNavigateOrBypassPredicate()
        {
            var called=false;
            var command=new RelayCommand<LauncherPage>(_=>called=true,p=>p==LauncherPage.Installation);
            Assert.False(command.CanExecute("Unknown"));
            Assert.False(command.CanExecute("Home"));
            command.Execute("Unknown");
            Assert.False(called);
            Assert.True(command.CanExecute(LauncherPage.Installation));
        }
    }
}
