using OpenLoop.App;
using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// System One 的 state 各家实现不一致：Dcision（100MillionSeek 的 jev-1.13-free）要对象，
    /// 只认字符串的实现会报「state must be a string」。按对方点名的另一种形态重发一次，其余失败不重试。
    /// </summary>
    public class DecisionEngineTests
    {
        [Theory]
        // 100MillionSeek 的原始报错：state 要对象——发的是字符串时才换对象重发
        [InlineData(400, "{\"error\":{\"message\":\"state must be an object\",\"type\":\"invalid_request_error\",\"code\":\"invalid_state\"}}", false, true)]
        // 已经发的是对象，同一条错误再重发没有意义
        [InlineData(400, "{\"error\":{\"message\":\"state must be an object\",\"type\":\"invalid_request_error\",\"code\":\"invalid_state\"}}", true, false)]
        // 要字符串：换原字符串重发一次
        [InlineData(400, "{\"error\":{\"message\":\"state must be a string\"}}", true, true)]
        [InlineData(422, "state must be a string", true, true)]
        // 空 body 的 400/422：语义不明，重发一次换一条能读的错误
        [InlineData(400, "", true, true)]
        [InlineData(422, "", false, true)]
        // 与 state 形态无关的失败不重发
        [InlineData(200, "", true, false)]
        [InlineData(401, "state must be a string", true, false)]
        [InlineData(404, "not found", false, false)]
        [InlineData(400, "{\"error\":{\"message\":\"Field message must be a number.\"}}", true, false)]
        [InlineData(422, "Field state must be a non-empty array.", true, false)]
        public void OtherShapeMightWork_only_when_the_other_state_shape_is_asked_for(
            int code, string body, bool sentObject, bool expected)
            => Assert.Equal(expected, DecisionEngine.OtherShapeMightWork(code, body, sentObject));
    }
}
