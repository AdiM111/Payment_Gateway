import { Info } from 'lucide-react';

interface MissingApiNoticeProps {
  title: string;
  missingEndpoints: string[];
  description: string;
}

export function MissingApiNotice({
  title,
  missingEndpoints,
  description,
}: MissingApiNoticeProps) {
  return (
    <div className="info-banner" role="note">
      <Info size={18} style={{ flexShrink: 0, marginTop: '2px' }} />
      <div>
        <strong style={{ display: 'block', marginBottom: '4px' }}>{title}</strong>
        <p style={{ margin: '0 0 8px', fontSize: '0.88rem' }}>{description}</p>
        <div style={{ display: 'flex', flexWrap: 'wrap', gap: '6px' }}>
          {missingEndpoints.map((ep) => (
            <code key={ep} className="mono code-pill">
              {ep}
            </code>
          ))}
        </div>
      </div>
    </div>
  );
}
