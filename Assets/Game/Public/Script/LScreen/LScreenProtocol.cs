using System;

// 所有游戏消息只使用下面五种数据结构；控制握手与可靠传输单独封装。
[Serializable]
public class LScreenPacket
{
    public string Sender, Target;
    public long Id, Sequence, Ack;
    public int Part, Count;
    public string Text;
}

[Serializable]
public class LScreenFrame
{
    public string Kind, Flow, Json;
    public int Round, Stamp;
    public double At;
}

[Serializable]
public class LScreenLoadData
{
    public string GameName, SceneName, MapPath;
    public int Level;
    public bool Home;
}

[Serializable]
public abstract class LScreenGameData
{
    public int Revision, Side, Index;
    public int LeftScore, RightScore;
    public bool Running, Preparing, Correct;
    public float Remaining, QuestionRemaining;
    public bool TimerRunning;
}

[Serializable]
public class MathGameData : LScreenGameData
{
    public int[] LeftAnswers, RightAnswers;
    public bool LeftEnabled, RightEnabled;
}

[Serializable]
public class PuzzleGameData : LScreenGameData
{
    public int QuestionIndex;
    public int[] AnswerIndices, AnswerAngles;
    public bool[] Enabled, Solved;
}

[Serializable]
public class MemoryGameData : LScreenGameData
{
    public int[] Numbers;
    public bool[] LeftLocked, RightLocked;
    public bool LeftEnabled, RightEnabled;
}

[Serializable]
public class CoinGameData : LScreenGameData
{
    public int[] LeftPlan, RightPlan;
    public bool[] LeftVisible, RightVisible;
    public bool Enabled;
}

[Serializable]
public class MazeGameData : LScreenGameData
{
    public int LeftVersion, RightVersion, LeftCell, RightCell;
    public bool LeftEnabled, RightEnabled;
}
