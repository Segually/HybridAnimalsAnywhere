// The game gives every sound to the browser as it is in its file. Mods have those from Android, which start with "FSB5".
export function changeSounds(Mods) {
  const isAndroid = data => data instanceof ArrayBuffer && data.byteLength > 64 && new DataView(data).getUint32(0) === 0x46534235;
  const change = data => Mods.ConvertSound(new Uint8Array(data)).slice();

  const decode = BaseAudioContext.prototype.decodeAudioData;
  BaseAudioContext.prototype.decodeAudioData = function (data, ...then) { return decode.call(this, isAndroid(data) ? change(data).buffer : data, ...then); };

  // Long sounds are played from a file instead.
  const Original = Blob;
  globalThis.Blob = class Blob extends Original {
    constructor(parts, options) {
      if (parts?.length !== 1 || !isAndroid(parts[0])) { super(parts, options); return; }
      const sound = change(parts[0]);
      super([sound], { type: sound[0] === 82 ? 'audio/wav' : 'audio/ogg' });
    }
  };
}
