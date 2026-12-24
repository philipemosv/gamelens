import { Routes } from '@angular/router';

export const routes: Routes = [
  {
    path: '',
    title: 'GameLens',
    // The home page is dark from top to bottom, footer included.
    data: { dark: true },
    loadComponent: () => import('./pages/search-page').then((m) => m.SearchPage),
  },
  {
    path: 'games/:appId',
    loadComponent: () => import('./pages/report-page').then((m) => m.ReportPage),
  },
  {
    path: '**',
    title: 'Not found · GameLens',
    loadComponent: () => import('./pages/not-found-page').then((m) => m.NotFoundPage),
  },
];
