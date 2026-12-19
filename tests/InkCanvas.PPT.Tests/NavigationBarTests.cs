using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Ink_Canvas.Controls;
using Xunit;

namespace InkCanvas.PPT.Tests
{
    public class NavigationBarTests
    {
        [Fact]
        public Task PageLabelsReflectTheCurrentPageAndClearWhenNoShowIsActive() => TestWorkspace.OnSta(() =>
        {
            var bar = new PPTNavBar();
            var page = Assert.IsType<TextBlock>(bar.FindName("PageNowText"));
            var total = Assert.IsType<TextBlock>(bar.FindName("PageTotalText"));
            Assert.Equal(("?", "/ ?"), (page.Text, total.Text));

            bar.CurrentSlide = 3;
            bar.TotalSlides = 8;
            Assert.Equal(("3", "/ 8"), (page.Text, total.Text));

            bar.CurrentSlide = 0;
            Assert.Equal(("?", "/ ?"), (page.Text, total.Text));
        });

        [Theory]
        [InlineData(PPTNavBar.NavDirection.LeftBottom)]
        [InlineData(PPTNavBar.NavDirection.RightBottom)]
        [InlineData(PPTNavBar.NavDirection.LeftSide)]
        [InlineData(PPTNavBar.NavDirection.RightSide)]
        public Task PreviewFollowsCurrentSlideAndNotifiesWhenOpenedOrClosed(PPTNavBar.NavDirection direction) => TestWorkspace.OnSta(() =>
        {
            var bar = new PPTNavBar { Direction = direction, CurrentSlide = 2, TotalSlides = 3 };
            var list = Assert.IsType<ListBox>(bar.FindName("PreviewList"));
            var expandedStates = new List<bool>();
            bar.PreviewExpandedChanged += (_, expanded) => expandedStates.Add(expanded);
            bar.PreviewItems = new[]
            {
                new PPTNavBar.PreviewItem { SlideNumber = 1 },
                new PPTNavBar.PreviewItem { SlideNumber = 2 },
                new PPTNavBar.PreviewItem { SlideNumber = 3 }
            };

            bar.IsPreviewExpanded = true;
            Assert.Equal(Visibility.Visible, list.Visibility);
            Assert.Equal(2, Assert.IsType<PPTNavBar.PreviewItem>(list.SelectedItem).SlideNumber);
            bar.CurrentSlide = 3;
            Assert.Equal(3, Assert.IsType<PPTNavBar.PreviewItem>(list.SelectedItem).SlideNumber);
            bar.IsPreviewExpanded = false;
            Assert.Equal(Visibility.Collapsed, list.Visibility);
            Assert.Equal(new[] { true, false }, expandedStates);
        });
    }
}
