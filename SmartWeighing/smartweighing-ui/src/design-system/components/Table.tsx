import '../components.css'

export interface TableColumn {
  key: string
  label: string
  numeric?: boolean
  width?: string
  render?: (value: unknown) => React.ReactNode
}

export interface TableProps<T> {
  columns: TableColumn[]
  data: T[]
  rowKey?: (item: T, index: number) => string | number
  className?: string
}

const Table = <T,>({
  columns,
  data,
  rowKey = (_item: T, index: number) => index,
  className = '',
}: TableProps<T>) => {
  return (
    <div className="table-wrapper">
      <table className={`table ${className}`}>
        <thead>
          <tr>
            {columns.map((col) => (
              <th
                key={col.key}
                className={col.numeric ? 'numeric' : ''}
                style={col.width ? { width: col.width } : undefined}
              >
                {col.label}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {data.map((item, index) => {
            const key = rowKey(item, index)
            return (
              <tr key={key}>
                {columns.map((col) => {
                  const value = item[col.key as keyof T]
                  const rendered = col.render
                    ? col.render(value)
                    : (String(value) as React.ReactNode)
                  return (
                    <td
                      key={col.key}
                      className={col.numeric ? 'numeric' : ''}
                    >
                      {rendered}
                    </td>
                  )
                })}
              </tr>
            )
          })}
        </tbody>
      </table>
    </div>
  )
}

Table.displayName = 'Table'
export default Table
