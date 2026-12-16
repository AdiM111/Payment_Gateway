import type { ReactNode } from 'react';

interface DataTableShellProps {
  columns: string[];
  children: ReactNode;
}

export function DataTableShell({ columns, children }: DataTableShellProps) {
  return (
    <div className="table-wrapper">
      <table className="data-table">
        <thead>
          <tr>
            {columns.map((column) => (
              <th key={column} scope="col">
                {column}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>{children}</tbody>
      </table>
    </div>
  );
}
