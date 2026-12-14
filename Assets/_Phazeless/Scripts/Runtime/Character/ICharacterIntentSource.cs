namespace Phazeless.Character
{
    /// <summary>
    /// Something that makes a character's intent frame by frame and keeps what it made since it
    /// was last asked (as <see cref="PlayerController"/> does for a co-op client): whoever sends
    /// the intent over the network takes it with <see cref="ConsumeIntent"/>.
    /// </summary>
    public interface ICharacterIntentSource
    {
        /// <summary>Everything since the last call, merged (see <see cref="CharacterIntentAccumulator"/>).</summary>
        CharacterIntent ConsumeIntent();
    }
}
