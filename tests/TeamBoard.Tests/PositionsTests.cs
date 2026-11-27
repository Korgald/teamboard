using TeamBoard.Services;
using Xunit;

namespace TeamBoard.Tests;

public class PositionsTests
{
    [Fact]
    public void Between_with_no_neighbours_returns_step()
        => Assert.Equal(Positions.Step, Positions.Between(null, null));

    [Fact]
    public void Between_at_the_end_adds_step_to_previous()
        => Assert.Equal(40, Positions.Between(30, null));

    [Fact]
    public void Between_at_the_start_subtracts_step_from_next()
        => Assert.Equal(0, Positions.Between(null, 10));

    [Theory]
    [InlineData(10, 20, 15)]
    [InlineData(10, 12, 11)]
    [InlineData(10, 13, 11)]
    public void Between_two_neighbours_returns_value_strictly_between(int prev, int next, int expected)
    {
        var result = Positions.Between(prev, next);
        Assert.Equal(expected, result);
        Assert.InRange(result!.Value, prev + 1, next - 1);
    }

    [Theory]
    [InlineData(10, 11)]   // соседние числа — вставить некуда
    [InlineData(10, 10)]
    [InlineData(20, 10)]   // нарушенный порядок тоже требует перенумерации
    public void Between_without_room_returns_null(int prev, int next)
        => Assert.Null(Positions.Between(prev, next));

    [Fact]
    public void Renumber_assigns_step_multiples_in_list_order()
    {
        var items = new List<int[]> { new[] { 0 }, new[] { 0 }, new[] { 0 } };

        Positions.Renumber(items, (item, pos) => item[0] = pos);

        Assert.Equal(new[] { 10, 20, 30 }, items.Select(i => i[0]).ToArray());
    }
}
