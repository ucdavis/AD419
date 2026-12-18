import { HttpError } from '@/lib/api.ts';
import {
  type CsvColumn,
  downloadBlob,
  downloadExcelCsv,
  toExcelCsv,
} from '@/lib/csv.ts';
import { useEffect, useRef, useState } from 'react';

export interface ExportDataButtonProps<T> {
  className?: string;
  columns: CsvColumn<T>[];
  data: T[];
  disabled?: boolean;
  filename: string;
  label?: string;
}

export function ExportDataButton<T>({
  className = '',
  columns,
  data,
  disabled = false,
  filename,
  label = 'Export',
}: ExportDataButtonProps<T>) {
  const handleExport = () => {
    const csv = toExcelCsv(data, columns);
    downloadExcelCsv(csv, filename);
  };

  return (
    <button
      className={`btn btn-sm ${className}`.trim()}
      disabled={disabled}
      onClick={handleExport}
      type="button"
    >
      <svg
        aria-hidden="true"
        className="h-4 w-4"
        fill="none"
        stroke="currentColor"
        viewBox="0 0 24 24"
        xmlns="http://www.w3.org/2000/svg"
      >
        <path
          d="M12 16V4m0 12 4-4m-4 4-4-4M5 20h14"
          strokeLinecap="round"
          strokeLinejoin="round"
          strokeWidth={2}
        />
      </svg>
      {label}
    </button>
  );
}

interface ExportEndpointButtonProps {
  className?: string;
  disabled?: boolean;
  filename?: string;
  label?: string;
  onError?: (error: unknown) => void;
  onSuccess?: () => void;
  pendingLabel?: string;
  url: string;
}

function filenameFromContentDisposition(header: string | null) {
  if (!header) {
    return null;
  }

  const encodedFilename = /filename\*=utf-8''([^;]+)/i.exec(header);
  if (encodedFilename?.[1]) {
    return decodeURIComponent(encodedFilename[1].replaceAll('"', ''));
  }

  const quotedFilename = /filename="([^"]+)"/i.exec(header);
  if (quotedFilename?.[1]) {
    return quotedFilename[1];
  }

  const filename = /filename=([^;]+)/i.exec(header);
  return filename?.[1]?.trim() ?? null;
}

function isJsonContentType(contentType: string | null) {
  const mediaType = contentType?.split(';')[0]?.trim().toLowerCase();
  return (
    mediaType === 'application/json' || mediaType?.endsWith('+json') === true
  );
}

async function readErrorBody(response: Response) {
  const text = await response.text();
  if (!text) {
    return undefined;
  }

  if (isJsonContentType(response.headers.get('content-type'))) {
    try {
      return JSON.parse(text) as unknown;
    } catch {
      return text;
    }
  }

  return text;
}

export function ExportEndpointButton({
  className = '',
  disabled = false,
  filename = 'export.csv',
  label = 'Export',
  onError,
  onSuccess,
  pendingLabel = 'Exporting...',
  url,
}: ExportEndpointButtonProps) {
  const [pendingRequest, setPendingRequest] = useState<{
    controller: AbortController;
    url: string;
  } | null>(null);
  const isPending =
    pendingRequest?.url === url && !pendingRequest.controller.signal.aborted;

  const activeRequest = useRef<AbortController | null>(null);
  useEffect(
    () => () => {
      activeRequest.current?.abort();
      activeRequest.current = null;
    },
    [url]
  );
  const handleExport = async () => {
    const controller = new AbortController();
    activeRequest.current = controller;
    setPendingRequest({ controller, url });

    try {
      const response = await fetch(url, {
        credentials: 'same-origin',
        headers: { Accept: 'text/csv' },
        signal: controller.signal,
      });

      if (!response.ok) {
        throw new HttpError(
          response.status,
          url,
          await readErrorBody(response)
        );
      }

      const blob = await response.blob();
      if (controller.signal.aborted) {
        return;
      }
      downloadBlob(
        blob,
        filenameFromContentDisposition(
          response.headers.get('content-disposition')
        ) ?? filename
      );
      onSuccess?.();
    } catch (error) {
      if (!controller.signal.aborted) {
        onError?.(error);
      }
    } finally {
      if (activeRequest.current === controller) {
        activeRequest.current = null;
        setPendingRequest(null);
      }
    }
  };

  return (
    <button
      className={`btn btn-sm ${className}`.trim()}
      disabled={disabled || isPending}
      onClick={() => void handleExport()}
      type="button"
    >
      <svg
        aria-hidden="true"
        className="h-4 w-4"
        fill="none"
        stroke="currentColor"
        viewBox="0 0 24 24"
        xmlns="http://www.w3.org/2000/svg"
      >
        <path
          d="M12 16V4m0 12 4-4m-4 4-4-4M5 20h14"
          strokeLinecap="round"
          strokeLinejoin="round"
          strokeWidth={2}
        />
      </svg>
      {isPending ? pendingLabel : label}
    </button>
  );
}
