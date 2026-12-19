using App.Shared.Services.Tools;

namespace Wizionic.Tests;

public class ThreeDIntentTests
{
    [Theory]
    [InlineData("3d")]
    [InlineData("make this image 3D")]
    [InlineData("turn it into a 3D model")]
    [InlineData("export a GLB")]
    [InlineData("save this as an STL")]
    [InlineData("make a glb of this image")]
    [InlineData("Please make a really cool 3d character starting from this flat face so the face is still recognizable as the original.")]
    [InlineData("Create a low-poly 3D object from this image")]
    public void Real_3d_requests_are_detected(string message)
    {
        Assert.True(ContextualRequestRouter.MessageSuggests3DTools(message));
    }

    [Theory]
    [InlineData("mostly the build passed")]
    [InlineData("postlogin redirect failed")]
    [InlineData("Here is the terminal output:\nbuild/3d/foo.o\nmostly warnings\nstl cache miss\nmake: Nothing to be done")]
    [InlineData("copy the file to dist/model.glb")]
    [InlineData("a note about 3D printing")]
    public void Pasted_logs_and_passing_mentions_are_not_3d_requests(string message)
    {
        Assert.False(ContextualRequestRouter.MessageSuggests3DTools(message));
    }
}
