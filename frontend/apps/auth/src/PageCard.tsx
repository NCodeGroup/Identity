import type { ReactNode } from 'react';
import Box from '@mui/material/Box';
import CardContent from '@mui/material/CardContent';
import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { TenantCard } from '@ncodegroup/identity-ui';

export type PageCardProps = {
  /** The heading of the page. */
  readonly title: string;
  readonly children: ReactNode;
};

/** The card in the middle of a second-factor page, with the page's heading above its content. */
export function PageCard({ title, children }: PageCardProps) {
  return (
    <Box
      sx={{
        minHeight: '100vh',
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'center',
        p: 2,
      }}
    >
      <TenantCard maxWidth={440}>
        <CardContent>
          <Stack spacing={3}>
            <Typography variant="h5" component="h1">
              {title}
            </Typography>
            {children}
          </Stack>
        </CardContent>
      </TenantCard>
    </Box>
  );
}
