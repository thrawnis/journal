import { blurReveal, useBlurShown } from '../utils/blur';
import Icon from './Icon';

/** While blurred text is shown (after the person confirmed it's them): "Blur again". */
export default function BlurAgain() {
  const shown = useBlurShown();
  if (!shown) return null;
  return (
    <button type="button" className="btn btn-small btn-ghost" onClick={() => blurReveal.hide()} title="Blurred text is shown on this device">
      <Icon name="blur" size={16} /> Blur again
    </button>
  );
}
