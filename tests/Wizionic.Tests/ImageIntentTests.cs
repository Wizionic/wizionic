using App.Shared.Services.Tools;

namespace Wizionic.Tests;

public class ImageIntentTests
{
    [Theory]
    [InlineData("Please make a really cool 3d character starting from this flat face so the face is still recognizable as the original.")]
    [InlineData("Please make a really cool body and wizard wand for this image. Also, it should no longer be flat like the face.")]
    [InlineData("Edit this image and make the background transparent")]
    [InlineData("Change the hat in this photo to red")]
    [InlineData("Turn this picture into a watercolor painting")]
    public void Requests_that_transform_an_existing_image_are_image_intents(string message)
    {
        Assert.True(ContextualRequestRouter.MessageSuggestsImageTools(message));
    }

    [Theory]
    [InlineData("What is this image about?")]
    [InlineData("I really like this picture")]
    [InlineData("Why does this photo look blurry?")]
    [InlineData("Here is the terminal output:\nmostly warnings\npostlogin failed")]
    public void Questions_and_non_image_requests_are_not_image_intents(string message)
    {
        Assert.False(ContextualRequestRouter.MessageSuggestsImageTools(message));
    }
}
