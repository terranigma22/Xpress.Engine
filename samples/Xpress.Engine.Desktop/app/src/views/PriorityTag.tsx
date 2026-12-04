import type { TargetView } from '../api';

/** «↑2»: su lector lo atiende antes que a los de menos prioridad. Nada si no tiene. */
export function PriorityTag({ t }: { t: TargetView }) {
  if (!t.priority) return null;
  return (
    <span className="prio" data-tip={`Prioridad ${t.priority}: su lector lo atiende antes\nClic derecho para bajarla o quitarla`}>
      ↑{t.priority}
    </span>
  );
}
